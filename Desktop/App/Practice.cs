using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace HexDesk
{
    internal sealed class Practice : Form
    {
        private static readonly Color Gold = Color.FromArgb(251, 209, 137);
        private static readonly Color Mint = Color.FromArgb(103, 233, 202);
        private static readonly Color Ivory = Color.FromArgb(255, 246, 222);
        private static readonly Color Muted = Color.FromArgb(154, 181, 205);
        private static readonly Color Night = Color.FromArgb(8, 16, 29);
        private readonly Aug[] pool, slots = new Aug[4];
        private readonly string heroName;
        private int count = 3, next, changes, hovered = -1, pressed = -1;
        private Keys held;

        internal Practice(int hero):this(hero,Screen.PrimaryScreen.WorkingArea) {}
        internal Practice(int hero,Rectangle work)
        {
            Text = "海斗助手  ·  模拟卡面";
            BackColor = Night;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = KeyPreview = ResizeRedraw = true;
            StartPosition = FormStartPosition.Manual;
            int width = new[] { 3840, 2560, 1920, 1600, 1440, 1280, 1120, 960, 816 }
                .FirstOrDefault(w => w + 60 <= work.Width && w * 9 / 16 + 96 <= work.Height);
            if (width == 0) width = 800;
            MinimumSize = new Size(800, 490);
            ClientSize = new Size(width, width * 9 / 16);
            Location=new Point(work.Left+(work.Width-Width)/2,work.Top+(work.Height-Height)/2);
            Hero selected = Book.Heroes.FirstOrDefault(b => b.Id == hero);
            heroName = selected == null ? "未选英雄" : selected.Name;
            var ids = new HashSet<int>(Book.Stats(hero, 0, new int[0]).Where(s => s.Count > 0).Select(s => s.Id));
            pool = Book.Augments.Where(a => ids.Contains(a.Id) && a.Name.Length >= 2 && a.Name.Length <= 5
                && a.Name.All(c => c >= '一' && c <= '鿿'))
                .OrderBy(a => a.Id).ToArray();
            for (; next < Math.Min(4, pool.Length); next++) slots[next] = pool[next];
        }

        private float Zoom { get { return Math.Min(ClientSize.Width / 1280f, ClientSize.Height / 720f); } }
        private int XAt(int index) { return 640 + (2 * index - count + 1) * 123; }
        private Rectangle HitBox(int index)
        {
            if (index >= 4) return new Rectangle(1014 + (index - 4) * 107, 18, 104, 40);
            return new Rectangle(XAt(index) - 83, 555, 166, 49);
        }

        private int Hit(Point pt)
        {
            if (Zoom <= 0 || pool.Length < 5) return -1;
            var p = new Point((int)((pt.X - ClientSize.Width * .5f) / Zoom + 640),
                (int)((pt.Y - ClientSize.Height * .5f) / Zoom + 360));
            for (int i = 0; i < 6; i++)
                if ((i < count || i >= 4) && HitBox(i).Contains(p)) return i;
            return -1;
        }

        private void Act(int id)
        {
            if (pool.Length < 5 || id < 0 || id >= 6) return;
            if (id >= 4) count = id - 1;
            else if (id < count)
            {
                Aug card;
                do { card = pool[next]; next = (next + 1) % pool.Length; } while (slots.Contains(card));
                slots[id] = card;
                changes++;
            }
            pressed = -1;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = Hit(e.Location);
            if (hit == hovered) return;
            hovered = hit;
            Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = pressed = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { pressed = Hit(e.Location); Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int id = Hit(e.Location);
            if (id >= 0 && id == pressed) Act(id);
            pressed = -1;
            Invalidate();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Modifiers != Keys.None || held == e.KeyCode) return;
            if (e.KeyCode == Keys.Escape) { Close(); return; }
            int id = e.KeyCode == Keys.T ? (count == 3 ? 5 : 4) :
                e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D4 ? e.KeyCode - Keys.D1 :
                e.KeyCode >= Keys.NumPad1 && e.KeyCode <= Keys.NumPad4 ? e.KeyCode - Keys.NumPad1 : -1;
            if (id < 0) return;
            held = e.KeyCode;
            e.SuppressKeyPress = true;
            Act(id);
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (held == e.KeyCode) held = Keys.None;
            base.OnKeyUp(e);
        }
        protected override void OnDeactivate(EventArgs e)
        {
            held = Keys.None;
            pressed = -1;
            base.OnDeactivate(e);
        }

        private static Color Fade(Color c, int a) { return Color.FromArgb(a, c); }
        private static void Label(Graphics g, string value, float x, float y, float px, Color ink, bool bold = false)
        {
            using (var f = new Font("Microsoft YaHei UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (var b = new SolidBrush(ink))
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center }) g.DrawString(value, f, b, x, y, fmt);
        }
        private static void Line(Graphics g, Color c, float x, float y, float u, float v, float width = 1)
        {
            using (var pen = new Pen(c, width)) g.DrawLine(pen, x, y, u, v);
        }
        private static void Shape(Graphics g, Color c, params int[] xy)
        {
            var points = new Point[xy.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = new Point(xy[i * 2], xy[i * 2 + 1]);
            using (var b = new SolidBrush(c)) g.FillPolygon(b, points);
        }
        private static void Glow(Graphics g, float x, float y, float rx, float ry, Color c)
        {
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(x-rx, y-ry, rx*2, ry*2);
                using (var b = new PathGradientBrush(path) { CenterColor = c, SurroundColors = new[] { Fade(c, 0) } })
                    g.FillPath(b, path);
            }
        }
        private static void Panel(Graphics g, int x, int y, int w, int h, int r, Color top, Color bottom, Color edge)
        {
            var points = new[] { new Point(x+r,y), new Point(x+w-r,y), new Point(x+w,y+r), new Point(x+w,y+h-r),
                new Point(x+w-r,y+h), new Point(x+r,y+h), new Point(x,y+h-r), new Point(x,y+r) };
            using (var fill = new LinearGradientBrush(new Rectangle(x,y,w,h), top,bottom,90f))
            using (var pen = new Pen(edge, 1.25f))
            {
                g.FillPolygon(fill,points);
                g.DrawPolygon(pen,points);
            }
        }
        private static void Spark(Graphics g, int x, int y, int r, Color c)
        {
            int k = Math.Max(1, r / 4);
            Shape(g,c,x,y-r,x+k,y-k,x+r,y,x+k,y+k,x,y+r,x-k,y+k,x-r,y,x-k,y-k);
        }

        private void Card(Graphics g, int i)
        {
            int x = XAt(i);
            Aug a = slots[i];
            Color c = a.Rarity == 3 ? Color.FromArgb(189,164,255) : a.Rarity == 2 ? Gold : Mint;
            string grade = a.Rarity == 3 ? "棱彩" : a.Rarity == 2 ? "黄金" : "白银";
            bool over = hovered == i;
            Panel(g,x-112,106,224,421,18,Color.FromArgb(20,36,55),Color.FromArgb(10,24,39),Fade(c,over ? 240:135));
            Panel(g,x-105,113,210,407,14,Color.FromArgb(13,27,45),Color.FromArgb(13,30,44),Fade(c,44));
            Glow(g,x,155,100,103,Fade(c,39));
            using (var pen = new Pen(Fade(c,41)))
                for (int j=0;j<4;j++) g.DrawArc(pen,x-88-j*9,95-j*9,176+j*18,135+j*18,32,116);
            for (int sign=-1;sign<=1;sign+=2)
            {
                Line(g,c,x+sign*64,106,x+sign*94,106,2);
                Line(g,c,x+sign*94,106,x+sign*112,124,2);
                Line(g,c,x+sign*112,124,x+sign*112,148,2);
                Line(g,Fade(c,130),x+sign*14,328,x+sign*81,328);
                Line(g,Fade(c,90),x+sign*35,494,x+sign*64,494);
            }
            // The score overlay occupies this upper region. Keep all essential
            // text and hit targets below it, even with a tall comparison banner.
            Shape(g,Fade(c,65),x,118,x+29,147,x,176,x-29,147);
            Shape(g,Night,x,121,x+26,147,x,173,x-26,147);
            Spark(g,x,147,17,c);
            Label(g,a.Name,x,296,Math.Min(Math.Max(26,20/Zoom),176f/a.Name.Length),Ivory,true);
            Spark(g,x,328,8,c);
            var saved = g.Save();
            g.TranslateTransform(x,409);
            Label(g,(i+1).ToString("00"),0,0,45,c,true);
            g.Restore(saved);
            Label(g,grade,x,494,15,c,true);
            var r = HitBox(i);
            var tint = pressed == i ? Fade(Mint,85) : over ? Fade(Mint,58) : Fade(c,24);
            Panel(g,r.X,r.Y,r.Width,r.Height,9,tint,Fade(c,12),over ? Mint : Fade(c,146));
            using (var pen = new Pen(over ? Mint : c,2.1f)) g.DrawArc(pen,x-54,571,16,16,-40,285);
            Shape(g,over ? Mint:c,x-45,567,x-45,575,x-52,571);
            Label(g,"重随",x-8,579,17,Ivory,true);
            Panel(g,x+29,566,27,26,4,Fade(c,23),Fade(c,18),Fade(c,110));
            Label(g,(i+1).ToString(),x+42,579,15,c,true);
        }

        private static void Shortcut(Graphics g,int x,string key,string text,int width)
        {
            Panel(g,x,663,width,31,5,Color.FromArgb(24,43,61),Color.FromArgb(16,31,48),Color.FromArgb(60,85,106));
            Label(g,key,x+width/2,678,14,Mint,true);
            Label(g,text,x+width+43,678,14,Muted);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(Night);
            if (Zoom <= 0) return;
            var saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.TranslateTransform((ClientSize.Width-1280*Zoom)/2,(ClientSize.Height-720*Zoom)/2);
            g.ScaleTransform(Zoom,Zoom);
            using (var b = new LinearGradientBrush(new Rectangle(0,0,1280,720),Color.FromArgb(11,24,42),Night,90f))
                g.FillRectangle(b,0,0,1280,720);
            Glow(g,640,304,630,360,Color.FromArgb(20,57,79));
            for (int i=0;i<6;i++)
            {
                int r=335+i*34;
                using (var pen = new Pen(Fade(Mint,13))) g.DrawEllipse(pen,640-r,318-r,2*r,2*r);
                for (int sign=-1;sign<=1;sign+=2)
                    Line(g,Fade(Gold,16),640+sign*(r+180),76,640+sign*(r-145),650);
            }
            for (int i=1;i<90;i++) Spark(g,(i*197)%1274,92+(i*137)%540,i%5==0?4:2,Fade(Gold,24+i%70));
            using (var b = new SolidBrush(Fade(Night,232)))
            { g.FillRectangle(b,0,0,1280,76); g.FillRectangle(b,0,643,1280,77); }
            Line(g,Fade(Mint,52),0,76,1280,76); Line(g,Fade(Mint,52),0,643,1280,643);
            Shape(g,Mint,43,18,60,37,43,57,26,37);
            Shape(g,Night,43,23,55,37,43,52,31,37); Spark(g,43,37,10,Gold);
            Label(g,"海斗助手",116,37,20,Ivory,true);
            Label(g,"模拟卡面",218,38,16,Mint);
            Label(g,heroName+"   /   已重随 "+changes+" 次",640,38,17,Muted);
            for (int i=4;i<=5;i++)
            {
                var rect = HitBox(i);
                bool selected = i == count+1;
                Color tint = selected ? Mint : hovered==i ? Ivory : Muted;
                Panel(g,rect.X,rect.Y,rect.Width,rect.Height,6,Fade(tint,selected?44:12),Fade(tint,10),Fade(tint,selected?168:64));
                Label(g,i==4?"三张":"四张",rect.X+52,38,16,tint,true);
            }
            if (pool.Length >= 5)
                for (int i=0;i<count;i++) Card(g,i);
            else Label(g,"该英雄可用样本不足，请换一位英雄",640,360,22,Ivory);
            Shortcut(g,110,"Ctrl + Shift + F8","单次识别",144);
            Shortcut(g,389,"Ctrl + Shift + F9","自动开关",144);
            Shortcut(g,668,"T","切换张数",34);
            Shortcut(g,842,"1 – 4","逐卡重随",66);
            Shortcut(g,1048,"Esc","退出",50);
            g.Restore(saved);
        }
    }
}
