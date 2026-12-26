using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace HexDesk
{
    public sealed partial class ToolsPanel
    {
        private sealed class Counter
        {
            internal TextBox Title;
            internal NumericUpDown Seconds;
            internal Label Display;
            internal Button Toggle;
            internal bool Running;
            private long remaining, due;

            internal void Reset()
            {
                Running = false;
                remaining = 0;
                Seconds.Enabled = true;
                Toggle.Text = "开始";
                Show((long)Seconds.Value * 1000, Soft);
            }

            internal void Switch(long now)
            {
                if (Running)
                {
                    if (Update(now)) return;
                    remaining = due - now;
                    Running = false;
                    Toggle.Text = "继续";
                    Show(remaining, Gold);
                }
                else
                {
                    due = now + (remaining > 0 ? remaining : (long)Seconds.Value * 1000);
                    Seconds.Enabled = false;
                    Toggle.Text = "暂停";
                    Running = true;
                    Update(now);
                }
            }

            internal bool Update(long now)
            {
                if (!Running) return false;
                if (now < due)
                {
                    Show(due - now, Mint);
                    return false;
                }
                Reset();
                Display.Text = "已到时";
                Display.ForeColor = Gold;
                return true;
            }

            private void Show(long ms, Color color)
            {
                long seconds = (ms + 999) / 1000;
                Display.Text = (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
                Display.ForeColor = color;
            }
        }

        private readonly List<Counter> timers = new List<Counter>();

        private Control TimerPage()
        {
            var page = Rows(52, 0, 0, 0, 64);
            page.Controls.Add(Caption("自定义倒计时    /    按需修改名称与秒数，三个计时器互相独立", Soft));
            foreach (var seconds in new[] { 30, 60, 120 })
            {
                var timer = new Counter();
                timers.Add(timer);
                var row = Cols(25, 13, 7, 23, 16, 16);
                row.BackColor = Card;
                row.Padding = new Padding(U(8));
                row.Margin = new Padding(0, U(3), 0, U(3));
                row.Controls.Add(timer.Title = Input("计时器名称", 22, "计时 " + timers.Count));
                row.Controls.Add(timer.Seconds = Number(1, 3599, seconds, "计时秒数"));
                row.Controls.Add(Caption("秒", Soft));
                row.Controls.Add(timer.Display = Caption("", Mint, large));
                row.Controls.Add(timer.Toggle = Btn("开始", () => { timer.Switch(clock.ElapsedMilliseconds); pulse.Start(); }, true));
                row.Controls.Add(Btn("重置", timer.Reset));
                foreach (Control c in row.Controls)
                {
                    if (c is Label) continue;
                    c.Dock = DockStyle.None;
                    c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                    c.Margin = new Padding(U(5), 0, U(5), 0);
                    if (c is Button) c.Height = U(40);
                }
                timer.Seconds.ValueChanged += (s, e) => timer.Reset();
                timer.Reset();
                page.Controls.Add(row);
            }
            page.Controls.Add(Caption("可设置 1 至 3599 秒。切页或停止识别后继续计时，关闭工具后结束。", Soft));
            return page;
        }

        private Control RoomPage()
        {
            var page = Rows(48, 40, 0, 0, 0, 0, 0, 52);
            var team = Cols(15, 13, 72);
            team.Controls.Add(Caption("计划人数", Soft));
            var count = Number(1, 5, 5, "计划组队人数");
            team.Controls.Add(count);
            var summary = Caption("", Mint, bold);
            team.Controls.Add(summary);
            page.Controls.Add(team);
            var head = Cols(12, 27, 38, 23);
            foreach (var h in new[] { "位置", "队内代称", "分工 / 备忘", "准备状态" }) head.Controls.Add(Caption(h, Soft));
            page.Controls.Add(head);
            var rows = new List<Control>();
            var ready = new List<CheckBox>();
            var tags = new List<TextBox>();
            Action update = () => {
                int n = (int)count.Value;
                for (int i = 0; i < rows.Count; i++) rows[i].Enabled = i < n;
                var waiting = Enumerable.Range(0, n).Where(i => !ready[i].Checked).Select(i =>
                    string.IsNullOrWhiteSpace(tags[i].Text) ? (i + 1) + " 号" : tags[i].Text.Trim()).ToArray();
                summary.Text = "已准备 " + (n - waiting.Length) + "/" + n + "    ·    " +
                    (waiting.Length == 0 ? "全员准备，请手动开始匹配" : "等待 " + string.Join("、", waiting));
            };
            for (int i = 0; i < 5; i++)
            {
                var row = Cols(12, 27, 38, 23);
                rows.Add(row);
                row.BackColor = Card;
                row.Margin = new Padding(0, 0, 0, U(2));
                row.Controls.Add(Caption((i + 1).ToString("00"), Mint, bold));
                var tag = Input("队内代称 " + (i + 1), 12, i == 0 ? "自己" : "");
                tags.Add(tag);
                row.Controls.Add(tag);
                row.Controls.Add(Input("分工 " + (i + 1), 32));
                var mark = Check("已准备");
                ready.Add(mark);
                row.Controls.Add(mark);
                page.Controls.Add(row);
                mark.CheckedChanged += (s, e) => update();
                tag.TextChanged += (s, e) => update();
            }
            count.ValueChanged += (s, e) => {
                for (int i = (int)count.Value; i < ready.Count; i++) ready[i].Checked = false;
                update();
            };
            update();
            var actions = Cols(78, 22);
            actions.Controls.Add(Caption("可用位置代号代替昵称。下一局可保留分工，重新核对准备状态。", Soft));
            actions.Controls.Add(Btn("重置准备状态", () => { foreach (var mark in ready) mark.Checked = false; }));
            page.Controls.Add(actions);
            return page;
        }

        private sealed class Loot
        {
            internal string Name;
            internal int Owned, Goal;
            public override string ToString()
            {
                return Name + "     ·     已有 " + Owned + "  /  目标 " + Goal +
                    (Owned >= Goal ? "     ·     已达标" : "     ·     还差 " + (Goal - Owned));
            }
        }

        private Control LootPage()
        {
            var page = Rows(44, 44, 50, 0, 50);
            var summary = Caption("添加物品，按目标数量核对缺口。选择已有记录可修改数量。", Mint, bold);
            page.Controls.Add(summary);
            var head = Cols(38, 16, 16, 15, 15);
            foreach (var h in new[] { "物品名称", "已有数量", "目标数量", "", "" }) head.Controls.Add(Caption(h, Soft));
            page.Controls.Add(head);
            var editor = Cols(38, 16, 16, 15, 15);
            editor.BackColor = Card;
            var name = Input("物品名称", 24);
            var owned = Number(0, 999999, 0, "已有数量");
            var goal = Number(1, 999999, 1, "目标数量");
            editor.Controls.Add(name);
            editor.Controls.Add(owned);
            editor.Controls.Add(goal);
            var list = new ListBox { Dock = DockStyle.Fill, BackColor = Card, ForeColor = Light, BorderStyle = BorderStyle.None,
                IntegralHeight = false, Margin = new Padding(U(5), U(8), U(5), U(8)), AccessibleName = "战利品清单",
                HorizontalScrollbar = true, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = U(36) };
            list.DrawItem += (s, e) => {
                if (e.Index < 0 || e.Index >= list.Items.Count) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var fill = new SolidBrush(selected ? Active : Card)) e.Graphics.FillRectangle(fill, e.Bounds);
                var area = e.Bounds;
                area.X += U(8);
                TextRenderer.DrawText(e.Graphics, list.Items[e.Index].ToString(), list.Font, area, selected ? Mint : Light,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            };
            Action clear = () => { list.ClearSelected(); name.Clear(); owned.Value = 0; goal.Value = 1; };
            Action update = () => {
                int done = list.Items.Cast<Loot>().Count(item => item.Owned >= item.Goal);
                summary.Text = "共 " + list.Items.Count + " 项    ·    已达标 " + done + " 项    ·    还需收集 " + (list.Items.Count - done) + " 项";
            };
            list.SelectedIndexChanged += (s, e) => {
                var item = list.SelectedItem as Loot;
                if (item == null) return;
                name.Text = item.Name;
                owned.Value = item.Owned;
                goal.Value = item.Goal;
            };
            editor.Controls.Add(Btn("加入清单", () => {
                string key = name.Text.Trim();
                if (key == "") { status.Text = "请输入物品名称。"; return; }
                if (list.Items.Cast<Loot>().Any(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase)))
                { status.Text = "已有同名记录，请选择后更新。"; return; }
                list.Items.Add(new Loot { Name = key, Owned = (int)owned.Value, Goal = (int)goal.Value });
                list.TopIndex = list.Items.Count - 1;
                clear();
                update();
                status.Text = "已添加到本次清单，未保存到磁盘。";
            }, true));
            editor.Controls.Add(Btn("更新数量", () => {
                var item = list.SelectedItem as Loot;
                if (item == null || item.Name != name.Text.Trim()) { status.Text = "请先选择对应记录，名称需与选中项相同。"; return; }
                item.Owned = (int)owned.Value;
                item.Goal = (int)goal.Value;
                list.Invalidate();
                update();
                status.Text = "已更新选中项，未保存到磁盘。";
            }));
            page.Controls.Add(editor);
            page.Controls.Add(list);
            var actions = Cols(20, 20, 37, 23);
            actions.Controls.Add(Btn("清空输入", clear));
            actions.Controls.Add(Btn("移除选中项", () => {
                if (list.SelectedIndex < 0) { status.Text = "请选择要移除的记录。"; return; }
                list.Items.RemoveAt(list.SelectedIndex);
                clear();
                update();
                status.Text = "已从本次清单移除。";
            }));
            actions.Controls.Add(Caption("仅手工记录，不读取游戏库存", Soft));
            actions.Controls.Add(Btn("清单写入记事", () => {
                if (list.Items.Count == 0) { status.Text = "请先添加物品。"; return; }
                AppendNote("战利品清单 · 手填\r\n" + string.Join("\r\n", list.Items.Cast<Loot>()));
            }, true));
            page.Controls.Add(actions);
            return page;
        }

        private TextBox notes;
        private Label notePath;
        private const int NoteLimit = 20000;

        private Control NotesPage()
        {
            var page = Rows(52, 0, 45, 50);
            var toolbar = Cols(46, 18, 18, 18);
            toolbar.Controls.Add(Caption("复盘草稿    /    可添加带时间的段落", Mint, bold));
            foreach (string title in new[] { "关键节点", "出装取舍", "下局调整" })
                toolbar.Controls.Add(Btn(title, () => AppendNote(title + "  ")));
            page.Controls.Add(toolbar);
            notes = Input("赛后记事", NoteLimit);
            notes.Multiline = true;
            notes.Dock = DockStyle.Fill;
            notes.ScrollBars = ScrollBars.Vertical;
            notes.AcceptsReturn = true;
            notes.Margin = new Padding(U(6));
            notes.BackColor = Card;
            page.Controls.Add(notes);
            page.Controls.Add(notePath = Caption("保存至 %LOCALAPPDATA%\\HexDesk\\Notes，每次新建一份 TXT。", Soft));
            var actions = Cols(56, 20, 24);
            var size = Caption("0 / " + NoteLimit, Soft);
            notes.TextChanged += (s, e) => size.Text = notes.TextLength + " / " + NoteLimit + "  ·  当前草稿未保存";
            actions.Controls.Add(size);
            actions.Controls.Add(Btn("插入时间", () => AppendNote("")));
            actions.Controls.Add(Btn("另存本地 TXT", () => {
                if (string.IsNullOrWhiteSpace(notes.Text)) { status.Text = "草稿为空，请先输入内容。"; return; }
                try
                {
                    string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrEmpty(root)) throw new IOException();
                    string path = SaveNote(Path.Combine(root, "HexDesk", "Notes"), notes.Text);
                    notePath.Text = path;
                    size.Text = notes.TextLength + " / " + NoteLimit + "  ·  已保存";
                    status.Text = "已新建本地明文副本。可在文件资源管理器输入 %LOCALAPPDATA%\\HexDesk\\Notes 查看。";
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                    ex is System.Security.SecurityException || ex is ArgumentException || ex is NotSupportedException)
                {
                    status.Text = "未能完整保存，草稿已保留。请检查本地目录权限和磁盘空间。";
                }
            }, true));
            page.Controls.Add(actions);
            return page;
        }

        internal static string SaveNote(string folder, string body)
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" +
                Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(true))) writer.Write(body);
            return file;
        }

        private void AppendNote(string line)
        {
            string entry = (notes.TextLength == 0 ? "" : "\r\n") + "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line;
            if (entry.Length > NoteLimit - notes.TextLength) { status.Text = "记事空间不足，未追加。请先保存并精简草稿。"; return; }
            notes.AppendText(entry);
            status.Text = "已写入「赛后记事」草稿。关闭前请手动保存。";
        }
    }
}
