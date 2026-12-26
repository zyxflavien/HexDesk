using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HexDesk
{
    internal static class Ink
    {
        internal static readonly Color Night = C(0x0C131F), Panel = C(0x132032), Stroke = C(0x273B52),
            Text = C(0xEFF5FB), Soft = C(0xA7BCD0), Mint = C(0x59E3C5), Gold = C(0xF5D291),
            Hot = C(0x1E344A), Selected = C(0x174344), Alert = C(0xFFA599);
        internal static Color C(int rgb) { return Color.FromArgb(unchecked((int)0xff000000) | rgb); }
        internal static Color Rarity(int r) { return r == 3 ? C(0xCDB4FF) : r == 2 ? Gold : C(0xC7DEF3); }
        internal static string Rate(double value) { return (100 * value).ToString("0.0") + "%"; }
        internal static string Sample(int n) { return n.ToString("N0") + " 场" + (n < 1000 ? " · 少" : ""); }

        // All primary surfaces use the same logical pixel grid, including owner-drawn rows.
        internal static float Scale = 1;
        internal static int D(int n) { return (int)Math.Round(n * Scale); }
        private static readonly Dictionary<string,Font> fonts = new Dictionary<string,Font>();
        internal static Font Face(int size = 14, bool bold = false)
        {
            string key = D(size).ToString() + (bold ? "b" : "");
            Font f;
            if (!fonts.TryGetValue(key, out f))
                fonts[key] = f = new Font("Microsoft YaHei UI", D(size), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }
        internal static void Write(Graphics g, string s, Rectangle box, Color color, int size = 14, bool bold = false, bool right = false)
        {
            if (box.Width <= 0 || box.Height <= 0) return;
            TextRenderer.DrawText(g, s ?? "", Face(size, bold), box, color, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }
        internal static void Fill(Graphics g, Color c, Rectangle r)
        {
            using (var b = new SolidBrush(c)) g.FillRectangle(b,r);
        }
        internal static void Avatar(Graphics g, int id, Rectangle r)
        {
            Image img = Book.Portrait(id);
            if (img == null) { Fill(g, Stroke, r); return; }
            var saved = g.Save();
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(r);
                g.SetClip(path, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img,r);
            }
            g.Restore(saved);
        }
        internal static void Gem(Graphics g, Rectangle r, Color c)
        {
            int x = r.Left, y = r.Top, w = r.Width, h = r.Height;
            var smooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(c, Math.Max(1,D(2))))
            {
                g.DrawPolygon(p, new [] {new Point(x+w/2,y),new Point(x+w,y+h/2),new Point(x+w/2,y+h),new Point(x,y+h/2)});
                g.DrawLine(p, x+w/2,y+h/3,x+w/2,y+h*2/3);
            }
            g.SmoothingMode = smooth;
        }
        internal static T Add<T>(Control parent, T child) where T:Control
        {
            parent.Controls.Add(child);
            return child;
        }
        internal static Button Btn(Control parent, string title, Action run)
        {
            var b = Add(parent,new Button { Text=title, FlatStyle=FlatStyle.Flat, Font=Face(14,true),
                ForeColor=Text, BackColor=Panel, Cursor=Cursors.Hand, UseMnemonic=false, UseVisualStyleBackColor=false });
            b.FlatAppearance.BorderSize=0;
            b.FlatAppearance.MouseOverBackColor=Hot;
            b.FlatAppearance.MouseDownBackColor=Stroke;
            b.Click += (s,e) => run();
            return b;
        }
        internal static void Mark(Button b, bool active)
        {
            b.ForeColor = active ? Mint : Soft;
            b.BackColor = active ? Selected : Panel;
        }
        internal static Label Caption(Control parent, string text, Color c, int size=14, bool bold=false)
        {
            return Add(parent,new Label {Text=text, Font=Face(size,bold), ForeColor=c, TextAlign=ContentAlignment.MiddleLeft,
                AutoEllipsis=true, UseMnemonic=false, BackColor=Color.Transparent});
        }
        internal static void Put(Control c,int x,int y,int w,int h)
        {
            c.SetBounds(D(x),D(y),D(w),D(h));
        }
        internal static int Units(int n) { return (int)(n / Scale); }
    }

    internal sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Ink.Panel; }
    }

    // Narrow, draggable thumb. Page steps and wheel events use the same row index.
    internal sealed class Rail : Control
    {
        private int current, drag=-1;
        internal int Maximum,LargeChange=1;
        internal event EventHandler ValueChanged;
        private int End { get { return Math.Max(0,Maximum-LargeChange+1); } }
        private int Thumb { get { return Math.Min(Height,Math.Max(Ink.D(24),Height*LargeChange/Math.Max(1,Maximum+1))); } }
        private int Offset { get { return current*(Height-Thumb)/Math.Max(1,End); } }
        internal int Value
        {
            get { return current; }
            set
            {
                int next=Math.Max(0,Math.Min(End,value));
                Invalidate();
                if (current==next) return;
                current=next;
                ValueChanged?.Invoke(this,EventArgs.Empty);
            }
        }
        internal Rail()
        {
            Width=Ink.D(12); DoubleBuffered=true; ResizeRedraw=true;
            BackColor=Ink.Panel; TabStop=false;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Ink.Fill(e.Graphics,drag<0?Ink.C(0x466078):Ink.Mint,new Rectangle(Width/4,Offset,Width/2,Thumb));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.Button!=MouseButtons.Left) return;
            if(e.Y<Offset) Value-=LargeChange;
            else if(e.Y>Offset+Thumb) Value+=LargeChange;
            else { drag=e.Y-Offset; Capture=true; Invalidate(); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag>=0 && Capture) Value=(e.Y-drag)*End/Math.Max(1,Height-Thumb);
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { drag=-1; Invalidate(); }
    }

    // Only paint visible rows. Selection is independent of the keyboard cursor.
    internal sealed class Rows : Control
    {
        private readonly Rail bar = new Rail();
        private int total, hot=-1, cursor=-1;
        internal int HeightPerRow;
        internal Action<Graphics,int,Rectangle,bool> Draw;
        internal Action<int,int> Choose;
        internal Func<int,string> Tip;
        private readonly ToolTip hint = new ToolTip { InitialDelay=380,AutoPopDelay=12000 };
        internal string EmptyText = "没有匹配项";
        internal Rows(int height)
        {
            HeightPerRow = Ink.D(height);
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Ink.Panel;
            TabStop=true;
            Cursor=Cursors.Hand;
            Controls.Add(bar);
            bar.Dock=DockStyle.Right;
            bar.ValueChanged += (s,e)=> { Hover(-1); Invalidate(); };
        }
        protected override void Dispose(bool disposing) { if (disposing) hint.Dispose(); base.Dispose(disposing); }
        private int Page { get { return Math.Max(1,Height/HeightPerRow); } }
        private int Last { get { return Math.Max(0,total-Page); } }
        internal void RefreshRows(int count,bool reset=true)
        {
            total=count;
            bar.Maximum=Math.Max(0,count-1);
            bar.LargeChange=Page;
            bar.Visible=Last>0;
            bar.Value=reset ? 0 : Math.Min(Last,bar.Value);
            if (reset) cursor=-1;
            Hover(-1);
            Invalidate();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (HeightPerRow>0) RefreshRows(total,false); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            bar.Value=Math.Max(0,Math.Min(Last,bar.Value-Math.Sign(e.Delta)*3));
        }
        private void Hover(int i)
        {
            if (hot==i) return;
            hot=i;
            hint.SetToolTip(this, i>=0 && i<total && Tip!=null ? Tip(i) : "");
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e) { Hover(bar.Value+e.Y/HeightPerRow); }
        protected override void OnMouseLeave(EventArgs e) { Hover(-1); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button!=MouseButtons.Left) return;
            Focus();
            cursor=bar.Value+e.Y/HeightPerRow;
            if (cursor<total) Choose(cursor,Width-(bar.Visible ? bar.Width:0)-e.X);
            Invalidate();
        }
        protected override bool IsInputKey(Keys k)
        {
            return k==Keys.Up || k==Keys.Down || k==Keys.Enter || base.IsInputKey(k);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (total==0) return;
            if (e.KeyCode==Keys.Enter && cursor>=0 && cursor<total) { Choose(cursor,0); return; }
            if (e.KeyCode!=Keys.Down && e.KeyCode!=Keys.Up) return;
            cursor=cursor<bar.Value || cursor>=bar.Value+Page ? bar.Value :
                Math.Max(0,Math.Min(total-1,cursor+(e.KeyCode==Keys.Down?1:-1)));
            bar.Value=Math.Max(0,Math.Min(cursor,Math.Max(bar.Value,cursor-Page+1)));
            Invalidate();
        }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            int width=Width-(bar.Visible ? bar.Width:0);
            if (total==0) Ink.Write(e.Graphics,EmptyText,new Rectangle(Ink.D(14),0,width-Ink.D(24),Ink.D(52)),Ink.Soft);
            for (int i=bar.Value, y=0; i<total && y<Height; i++,y+=HeightPerRow)
            {
                var rect=new Rectangle(0,y,width,HeightPerRow-1);
                Draw(e.Graphics,i,rect,hot==i || (cursor==i && Focused));
                Ink.Fill(e.Graphics,Ink.Stroke,new Rectangle(0,rect.Bottom,width,1));
            }
        }
    }
}
