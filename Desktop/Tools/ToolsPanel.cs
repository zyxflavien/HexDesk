using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Media;
using System.Windows.Forms;

namespace HexDesk
{
    public sealed partial class ToolsPanel : UserControl
    {
        private static readonly Color Night = Color.FromArgb(12, 19, 31), Card = Color.FromArgb(19, 32, 50),
            Raised = Color.FromArgb(33, 54, 76), Active = Color.FromArgb(23, 67, 68),
            Mint = Color.FromArgb(89, 227, 197), Gold = Color.FromArgb(245, 210, 145),
            Soft = Color.FromArgb(167, 188, 208), Light = Color.FromArgb(239, 245, 251);

        private readonly Font normal = new Font("Microsoft YaHei UI", 10f);
        private readonly Font bold = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        private readonly Font large = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Timer pulse = new Timer { Interval = 250 };
        private readonly Label phase, notice, status;
        private readonly CheckBox sound;
        private readonly Button[] tabs = new Button[5];
        private readonly Control[] pages;
        private ToolsReminders reminders = new ToolsReminders();
        private long scanned = -1;
        private int alerts;
        private static readonly string[] Hints = {
            "未识别阶段", "接受对局 · 请手动确认", "对局结算 · 请手动核对数据",
            "再来一局 · 请手动选择", "组队房间 · 请手动确认准备情况"
        };

        public ToolsPanel()
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            AutoScroll = true;
            Font = normal;
            BackColor = Night;
            ForeColor = Light;
            Size = new Size(U(850), U(530));
            var shell = Rows(54, 48, 0, 34);
            shell.MinimumSize = new Size(U(805), U(493));
            shell.Padding = new Padding(U(6));
            Controls.Add(shell);
            var head = Cols(43, 41, 16);
            head.BackColor = Card;
            head.Controls.Add(phase = Caption("", Mint, bold));
            head.Controls.Add(notice = Caption("", Soft));
            head.Controls.Add(sound = Check("声音提醒"));
            shell.Controls.Add(head);
            var nav = Cols(20, 20, 20, 20, 20);
            string[] names = { "画面复核", "局内计时", "组队房间", "战利品", "赛后记事" };
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                nav.Controls.Add(tabs[i] = Btn(names[i], () => Open(index)));
            }
            shell.Controls.Add(nav);
            var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            shell.Controls.Add(host);
            shell.Controls.Add(status = Caption("", Gold));
            pages = new Control[] { ReadingPage(), TimerPage(), RoomPage(), LootPage(), NotesPage() };
            foreach (Control page in pages)
            {
                page.Visible = false;
                host.Controls.Add(page);
            }
            ResetSession();
            Open(0);
            pulse.Tick += (s, e) => Tick();
            ResumeLayout(true);
        }

        private int U(int n) { return Ink.D(n); }

        private TableLayoutPanel Rows(params int[] sizes)
        {
            var p = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = sizes.Length };
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int n in sizes)
                p.RowStyles.Add(n == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, U(n)));
            return p;
        }

        private TableLayoutPanel Cols(params int[] widths)
        {
            var p = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = widths.Length, RowCount = 1 };
            p.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (int n in widths) p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, n));
            return p;
        }

        private Label Caption(string text, Color color, Font font = null)
        {
            return new Label { Text = text, ForeColor = color, Dock = DockStyle.Fill, UseMnemonic = false,
                Font = font ?? normal, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(U(7), 0, U(4), 0) };
        }

        private Button Btn(string text, Action run, bool primary = false)
        {
            var b = new Button { Dock = DockStyle.Fill, Text = text, FlatStyle = FlatStyle.Flat, UseMnemonic = false,
                BackColor = primary ? Active : Raised, ForeColor = primary ? Mint : Light, Cursor = Cursors.Hand,
                Margin = new Padding(U(4), U(5), U(4), U(5)), Font = bold };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 75, 94);
            b.Click += (s, e) => run();
            return b;
        }

        private CheckBox Check(string text)
        {
            return new CheckBox { Text = text, Dock = DockStyle.Fill, ForeColor = Light, UseMnemonic = false };
        }

        private TextBox Input(string title, int max = 40, string text = "")
        {
            return new TextBox { AccessibleName = title, BackColor = Night, ForeColor = Light, MaxLength = max,
                Text = text, Anchor = AnchorStyles.Left | AnchorStyles.Right, BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(U(6), 0, U(6), 0) };
        }

        private NumericUpDown Number(int min, int max, int value, string title)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = value, BackColor = Night, ForeColor = Light,
                AccessibleName = title, BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(U(6), 0, U(6), 0) };
        }

        private void Open(int index)
        {
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = i == index;
                tabs[i].BackColor = i == index ? Active : Card;
                tabs[i].ForeColor = i == index ? Mint : Soft;
            }
            status.Text = new[] {
                "仅识别所选窗口的可见文字。数值可能属于其他玩家，记入前请人工核对。",
                "手动倒计时，与游戏进度无关。启用声音后，计时结束和阶段变化均可提示。",
                "手动检查清单，仅本次使用。不会发送邀请或替你匹配。",
                "手动台账，仅本次使用。需要保留时可写入记事并保存。无账号连接或兑换操作。",
                "草稿仅本次使用。手动保存为本机明文，请勿填写账号或敏感信息。"
            }[index];
        }

        public void Observe(ScanFrame frame)
        {
            if (IsDisposed || Disposing) return;
            if (frame == null || !string.IsNullOrEmpty(frame.Error) || frame.Lines == null)
            {
                ResetSession();
                phase.Text = "识别失败 · 请检查窗口";
                return;
            }
            scanned = clock.ElapsedMilliseconds;
            var data = ToolsReading.Read(frame);
            phase.Text = Hints[(int)data.Phase];
            if (reminders.Observe(data.Phase, scanned))
            {
                alerts++;
                notice.Text = DateTime.Now.ToString("HH:mm:ss") + "  ·  第 " + alerts + " 次提醒  ·  " + phase.Text.Split(' ')[0];
                Chime();
            }
            Render(data, "当前扫描  " + DateTime.Now.ToString("HH:mm:ss"));
            pulse.Start();
        }

        public void ResetSession()
        {
            if (IsDisposed || Disposing) return;
            reminders = new ToolsReminders();
            scanned = -1;
            alerts = 0;
            phase.Text = "等待窗口识别";
            notice.Text = "仅提醒，操作请在游戏中完成";
            foreach (var box in corrected) box.Clear();
            Render(new ToolsReading(), "暂无画面");
            if (!timers.Any(t => t.Running)) pulse.Stop();
        }

        private void Tick()
        {
            long now = clock.ElapsedMilliseconds;
            if (scanned >= 0 && now - scanned >= 10000)
            {
                scanned = -1;
                phase.Text = "扫描已过期";
                Render(new ToolsReading(), "等待新画面");
                reminders.Observe(ToolsPhase.Unknown, now);
            }
            foreach (var timer in timers)
                if (timer.Update(now))
                {
                    status.Text = timer.Title.Text + "  ·  计时结束";
                    Chime();
                }
            if (scanned < 0 && !timers.Any(t => t.Running)) pulse.Stop();
        }

        private void Chime()
        {
            if (sound.Checked) SystemSounds.Asterisk.Play();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) pulse.Dispose();
            base.Dispose(disposing);
            if (disposing) { normal.Dispose(); bold.Dispose(); large.Dispose(); }
        }

        private readonly string[] fields = { "承受伤害", "治疗总量", "造成伤害 %", "受到伤害 %" };
        private readonly Label[] raw = new Label[4], source = new Label[4], compare = new Label[4];
        private readonly TextBox[] corrected = new TextBox[4];
        private Label stamp;
        private ToolsReading reading;

        private Control ReadingPage()
        {
            var page = Rows(42, 0, 0, 0, 0, 65, 50);
            var header = Cols(17, 18, 30, 18, 17);
            foreach (string h in new[] { "画面字段", "识别数值", "标签与纵坐标", "手动核对值", "复核" }) header.Controls.Add(Caption(h, Soft));
            page.Controls.Add(header);
            for (int i = 0; i < 4; i++)
            {
                var row = Cols(17, 18, 30, 18, 17);
                row.BackColor = Card;
                row.Margin = new Padding(0, 0, 0, U(3));
                row.Controls.Add(Caption(fields[i], Light, bold));
                row.Controls.Add(raw[i] = Caption("", Mint, bold));
                row.Controls.Add(source[i] = Caption("", Soft));
                row.Controls.Add(corrected[i] = Input(fields[i] + "核对值", 16));
                row.Controls.Add(compare[i] = Caption("", Gold));
                int index = i;
                corrected[i].TextChanged += (s, e) => Compare(index);
                page.Controls.Add(row);
            }
            page.Controls.Add(Caption("只读带标签的整数或百分比。区分 105%、+5% 和 -5%，请结合原标签确认增减方向。\r\n停止识别或切换窗口会清空核对值。扫描超过 10 秒失效，缺失字段不沿用旧数值。", Soft));
            var actions = Cols(39, 21, 20, 20);
            actions.Controls.Add(stamp = Caption("", Gold));
            actions.Controls.Add(Btn("清空核对值", () => { foreach (var box in corrected) box.Clear(); }));
            actions.Controls.Add(Btn("记录本帧", () => Record(false)));
            actions.Controls.Add(Btn("记录手填值", () => Record(true), true));
            page.Controls.Add(actions);
            return page;
        }

        private void Render(ToolsReading data, string title)
        {
            reading = data;
            stamp.Text = title;
            for (int i = 0; i < fields.Length; i++)
            {
                raw[i].Text = data.Values[i] ?? "不可读";
                raw[i].ForeColor = data.Values[i] == null ? Soft : Mint;
                source[i].Text = data.Sources[i] ?? "—";
                Compare(i);
            }
        }

        private void Compare(int i)
        {
            string s = corrected[i].Text.Trim();
            string n = ToolsReading.ParseValue(i, s);
            compare[i].Text = s == "" ? "—" : n == null ? (i < 2 ? "需整数" : "需百分比") :
                reading.Values[i] == null ? "仅手填" : n == reading.Values[i] ? "一致" : "有差异";
            compare[i].ForeColor = compare[i].Text == "一致" ? Mint : Gold;
        }

        private void Record(bool manual)
        {
            if (!manual && (scanned < 0 || clock.ElapsedMilliseconds - scanned >= 10000))
            {
                status.Text = "没有有效画面，请重新识别。";
                return;
            }
            var parts = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                string text = corrected[i].Text.Trim();
                string value = manual ? ToolsReading.ParseValue(i, text) : reading.Values[i];
                if (manual && text != "" && value == null)
                {
                    status.Text = fields[i] + "格式有误，请按上方示例修改。";
                    return;
                }
                if (value != null)
                {
                    string label = manual ? fields[i].TrimEnd(' ', '%') : reading.Sources[i].Split(' ')[0];
                    parts.Add(label + " " + value);
                }
            }
            if (parts.Count == 0) { status.Text = "暂无可记录的数值。"; return; }
            AppendNote((manual ? "手填" : "画面待核 · " + stamp.Text) + "  |  " + string.Join("  ·  ", parts));
        }
    }
}
