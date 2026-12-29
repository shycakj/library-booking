using System;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Library Booking")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]

namespace LibraryBooking
{
    internal static class App
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, @"Local\LibraryBooking.SingleUser", out first))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (!first)
                {
                    MessageBox.Show("已有一个预约窗口在运行。", "Library Booking");
                    return;
                }
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Application.Run(new Desktop());
            }
        }
    }


    internal sealed class Desktop : Form
    {
        static readonly Color Ink = Color.FromArgb(41, 39, 37);
        static readonly Color Muted = Color.FromArgb(101, 98, 92);
        static readonly Color Accent = Color.FromArgb(139, 55, 39);
        static readonly Color Edge = Color.FromArgb(204, 201, 194);
        static readonly Color Rule = Color.FromArgb(228, 225, 218);
        static readonly Color Linen = Color.FromArgb(248, 247, 243);
        static readonly Color Tint = Color.FromArgb(251, 240, 233);
        static readonly CultureInfo Zh = CultureInfo.GetCultureInfo("zh-CN");

        readonly Panel booking, settings, oncePane, dailyPane, footer;
        readonly Button setup, singleTab, repeatTab, start, stop, back, clear, adjust;
        readonly Label headline, status, destination, nextLabel, dateLabel, localClock;
        readonly TextBox rooms, account, password, url, model, key;
        readonly ComboBox weekday, weekend;
        readonly CheckBox preview;
        readonly DateTimePicker login;
        readonly RadioButton[] dates = new RadioButton[3], slots = new RadioButton[Plan.Slots.Length];
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        readonly Func<DateTime> now;
        readonly Func<string, bool> confirm;
        readonly Func<DateTime, Plan, CancellationToken, Task<string>> run;
        DateTime firstDate, next;
        TimeSpan loginTime;
        int previousMinute = -1;
        Plan plan;
        Vision vision;
        CancellationTokenSource cancel;
        bool busy, closing, daily, building, editing;

        static Font Ui(float size, bool bold)
        {
            return new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        static Panel Area(Control parent, int x, int y, int width, int height, Color color)
        {
            var panel = new Panel { Bounds = new Rectangle(x, y, width, height), BackColor = color };
            parent.Controls.Add(panel);
            return panel;
        }

        static Label Caption(Control parent, string text, int x, int y, int width, int height,
                             float size, Color color, bool bold = false)
        {
            var label = new Label {
                Bounds = new Rectangle(x, y, width, height), Text = text, UseMnemonic = false,
                Font = Ui(size, bold), ForeColor = color, TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent
            };
            parent.Controls.Add(label);
            return label;
        }

        static void RuleAt(Control parent, int y)
        {
            Area(parent, 0, y, parent.Width, 1, Rule);
        }

        static Button Action(Control parent, string name, string title, int x, int y, int width, bool primary)
        {
            var b = new Button {
                Name = name, Text = title, Bounds = new Rectangle(x, y, width, 38),
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
                Font = Ui(10, primary), BackColor = primary ? Accent : parent.BackColor,
                ForeColor = primary ? Color.White : Ink
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(111, 40, 29) : Tint;
            b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(98, 32, 22) : Rule;
            parent.Controls.Add(b);
            return b;
        }

        static RadioButton Choice(Control parent, string name, string text, int x, int y, int width)
        {
            var button = new RadioButton {
                Name = name, Text = text, AccessibleName = text, Appearance = Appearance.Button,
                Bounds = new Rectangle(x, y, width, 38), TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                ForeColor = Ink, BackColor = Color.White, Font = Ui(10, false)
            };
            button.FlatAppearance.BorderColor = Edge;
            button.FlatAppearance.CheckedBackColor = Tint;
            button.FlatAppearance.MouseOverBackColor = Linen;
            button.CheckedChanged += delegate {
                button.ForeColor = button.Checked ? Accent : Ink;
                button.FlatAppearance.BorderColor = button.Checked ? Accent : Edge;
                button.FlatAppearance.MouseOverBackColor = button.Checked ? Tint : Linen;
                button.FlatAppearance.BorderSize = button.Checked ? 2 : 1;
            };
            parent.Controls.Add(button);
            return button;
        }

        static TextBox Field(Control parent, string name, string title, int x, int y, int width,
                             bool secret = false)
        {
            Caption(parent, title, x - 2, y, width, 24, 10, Ink, true);
            var border = Area(parent, x, y + 32, width, 38, Edge);
            var inside = Area(border, 1, 1, width - 2, 36, Color.White);
            var field = new TextBox {
                Name = name, AccessibleName = title, UseSystemPasswordChar = secret,
                BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Ink,
                Bounds = new Rectangle(10, 8, width - 22, 22), MaxLength = 512, Font = Ui(10, false)
            };
            inside.Controls.Add(field);
            border.Click += delegate { field.Focus(); };
            inside.Click += delegate { field.Focus(); };
            field.Enter += delegate { border.BackColor = Accent; };
            field.Leave += delegate { border.BackColor = Edge; };
            return field;
        }

        static ComboBox SlotBox(Control parent, string name, string title, int x)
        {
            Caption(parent, title, x - 2, 111, 258, 24, 10, Ink, true);
            var box = new ComboBox {
                Name = name, AccessibleName = title, Bounds = new Rectangle(x, 146, 264, 32),
                Font = Ui(11, false), DropDownStyle = ComboBoxStyle.DropDownList
            };
            box.Items.AddRange(Plan.Slots);
            box.SelectedIndex = 1;
            parent.Controls.Add(box);
            return box;
        }

        static void Books(object sender, PaintEventArgs args)
        {
            var c = (Control)sender;
            var g = args.Graphics;
            g.ScaleTransform(c.Width / 36f, c.Height / 36f);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Accent))
            {
                g.FillRectangle(brush, 1, 6, 7, 27);
                g.FillRectangle(brush, 10, 2, 7, 31);
                g.FillPolygon(brush, new[] { new Point(18, 8), new Point(25, 6),
                    new Point(33, 31), new Point(26, 33) });
                g.FillRectangle(Brushes.White, 2, 11, 5, 2);
                g.FillRectangle(Brushes.White, 11, 26, 5, 2);
            }
        }

        public Desktop() : this(delegate { return Plan.Now; }) { }

        internal Desktop(Func<DateTime> current, Func<string, bool> ask = null,
                         Func<DateTime, Plan, CancellationToken, Task<string>> perform = null)
        {
            now = current;
            confirm = ask ?? Confirm;
            run = perform ?? ContactSchool;
            building = true;
            SuspendLayout();
            Text = "Library Booking";
            Font = Ui(10, false);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.White;
            ForeColor = Ink;
            ClientSize = new Size(612, 604);
            AutoScroll = true;

            var mark = Area(this, 31, 23, 36, 36, Color.White);
            mark.Paint += Books;
            headline = Caption(this, "自习室预约", 78, 16, 288, 48, 16, Ink, true);
            setup = Action(this, "openSettings", "账号与验证码设置", 424, 22, 158, false);
            setup.ForeColor = Accent;
            setup.Click += delegate { ShowSettings(true); };
            RuleAt(this, 80);

            booking = Area(this, 30, 81, 552, 366, Color.White);
            singleTab = Action(booking, "once", "单次预约", 0, 10, 88, false);
            repeatTab = Action(booking, "daily", "每天定时", 103, 10, 88, false);
            singleTab.Click += delegate { Mode(false); };
            repeatTab.Click += delegate { Mode(true); };
            localClock = Caption(booking, "", 262, 12, 290, 31, 9.5f, Muted);
            localClock.TextAlign = ContentAlignment.MiddleRight;
            RuleAt(booking, 49);
            oncePane = Area(booking, 0, 50, 552, 225, Color.White);
            dailyPane = Area(booking, 0, 50, 552, 225, Color.White);
            Caption(oncePane, "使用日期", -2, 17, 100, 25, 10, Ink, true);
            var dayGroup = Area(oncePane, 0, 49, 552, 38, Color.White);
            for (int i = 0; i < dates.Length; i++)
            {
                dates[i] = Choice(dayGroup, "day" + i, "", i * 188, 0, 176);
                dates[i].CheckedChanged += delegate(object sender, EventArgs e) {
                    if (!building && ((RadioButton)sender).Checked) { UpdateSlots(); OnEdit(); }
                };
            }
            Caption(oncePane, "使用时段", -2, 102, 100, 24, 10, Ink, true);
            dateLabel = Caption(oncePane, "", 143, 102, 409, 24, 9, Muted);
            dateLabel.TextAlign = ContentAlignment.MiddleRight;
            var times = Area(oncePane, 0, 134, 552, 86, Color.White);
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = Choice(times, "slot" + i, Plan.Slots[i].Replace("-", " – "), i%3 * 188, i/3 * 48, 176);
                slots[i].CheckedChanged += delegate { OnEdit(); };
            }
            slots[1].Checked = true;

            Caption(dailyPane, "每天登录时间", -2, 17, 190, 24, 10, Ink, true);
            login = new DateTimePicker {
                Name = "loginTime", AccessibleName = "每天登录时间，马来西亚时间",
                Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true,
                Font = Ui(12, false), Bounds = new Rectangle(0, 50, 132, 33),
                Value = now().Date + Plan.DefaultLogin
            };
            dailyPane.Controls.Add(login);
            login.ValueChanged += delegate { OnEdit(); };
            nextLabel = Caption(dailyPane, "", 157, 37, 395, 58, 10, Accent);
            nextLabel.Name = "schedule";
            weekday = SlotBox(dailyPane, "weekday", "周一至周五", 0);
            weekend = SlotBox(dailyPane, "weekend", "周六、周日", 288);
            weekday.SelectedIndexChanged += delegate { OnEdit(); };
            weekend.SelectedIndexChanged += delegate { OnEdit(); };
            Caption(dailyPane, "到点后登录，处理两天后的预约。窗口可以最小化，请保持电脑唤醒并联网。",
                -1, 182, 554, 39, 9.3f, Muted);

            rooms = Field(booking, "rooms", "房间顺序", 0, 289, 552);
            var roomNote = Caption(booking, "用逗号分隔，例如 N201, N202，左侧优先", 169, 289, 383, 24, 9, Muted);
            roomNote.TextAlign = ContentAlignment.MiddleRight;
            rooms.TextChanged += delegate { OnEdit(); };

            settings = Area(this, 30, 81, 552, 366, Color.White);
            settings.Visible = false;
            account = Field(settings, "account", "学号", 0, 19, 264);
            password = Field(settings, "password", "学校密码", 288, 19, 264, true);
            Caption(settings, "学号和密码只提交到 eservices.xmu.edu.my，关闭窗口后清空。", -1, 96, 553, 27, 9.2f, Muted);
            RuleAt(settings, 143);
            url = Field(settings, "endpoint", "验证码识别接口", 0, 162, 552);
            url.Text = "http://127.0.0.1:11434/v1/chat/completions";
            url.TextChanged += delegate { Destination(); };
            model = Field(settings, "model", "视觉模型名称", 0, 253, 264);
            key = Field(settings, "apiKey", "API 密钥（本机可留空）", 288, 253, 264, true);
            destination = Caption(settings, "", -1, 324, 553, 42, 9.2f, Muted);
            destination.Name = "destination";
            destination.AutoEllipsis = true;
            Destination();

            footer = Area(this, 0, 514, 612, 90, Linen);
            RuleAt(footer, 0);
            preview = new CheckBox { Name = "preview", Text = "仅查询空位", Checked = true,
                Bounds = new Rectangle(30, 24, 142, 40), Cursor = Cursors.Hand, ForeColor = Ink };
            footer.Controls.Add(preview);
            preview.CheckedChanged += delegate { OnEdit(); };
            start = Action(footer, "start", "查询空位", 414, 24, 168, true);
            stop = Action(footer, "stop", "停止并清空", 414, 24, 168, true);
            stop.Visible = false;
            stop.Click += delegate { Halt(); };
            adjust = Action(footer, "adjust", "调整定时", 274, 24, 124, false);
            adjust.Visible = false;
            adjust.Click += delegate {
                if (busy || cancel == null || !daily) return;
                Reset();
                Report("定时已暂停。修改后请重新启用。");
                login.Focus();
            };
            start.Click += async delegate { await BeginRun(); };
            back = Action(footer, "back", "返回预约", 414, 24, 168, true);
            back.Visible = false;
            back.Click += delegate { ShowSettings(false); };
            clear = Action(footer, "clear", "清空登录信息", 18, 24, 140, false);
            clear.Visible = false;
            clear.Click += delegate { Halt(); account.Focus(); };
            status = Caption(this, "", 29, 449, 554, 64, 9.2f, Muted);
            status.Name = "status";
            status.AutoEllipsis = true;
            status.Click += delegate {
                if (status.Text.Length > 54) MessageBox.Show(this, status.Text, "运行记录");
            };
            FormClosing += CloseSafely;
            clock.Interval = 1000;
            clock.Tick += async delegate { await Tick(); };
            Shown += delegate { FitScreen(); clock.Start(); };
            RefreshDates(now());
            Mode(false);
            building = false;
            OnEdit();
            ResumeLayout(true);
            FitScreen();
        }

        void FitScreen()
        {
            var bounds = Screen.FromControl(this).WorkingArea;
            if (Height <= bounds.Height && Width <= bounds.Width) return;
            var content = ClientSize;
            int chrome = Height - content.Height;
            AutoScrollMinSize = content;
            ClientSize = new Size(Math.Min(bounds.Width - 22, content.Width + SystemInformation.VerticalScrollBarWidth),
                                  Math.Min(content.Height, bounds.Height - chrome - 8));
            Top = bounds.Top + 4;
        }

        void Destination()
        {
            Uri u;
            bool valid = Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out u) &&
                         (u.Scheme == "https" || u.Scheme == "http") && u.Host.Length > 0;
            destination.Text = valid
                ? "验证码图片会发给 " + u.IdnHost + "。"
                : "请填写完整的接口地址，包括 /chat/completions。";
            destination.ForeColor = valid && u.IsLoopback ? Muted : Accent;
        }

        void ShowSettings(bool show)
        {
            if (cancel != null) return;
            editing = show;
            headline.Text = show ? "账号与验证码设置" : "自习室预约";
            settings.Visible = back.Visible = clear.Visible = show;
            booking.Visible = setup.Visible = start.Visible = preview.Visible = !show;
            AutoScrollPosition = Point.Empty;
            if (show) { Report("请使用支持图片输入的 Chat Completions 接口。"); account.Focus(); }
            else { OnEdit(); rooms.Focus(); }
        }

        void Mode(bool repeating)
        {
            if (cancel != null) return;
            daily = repeating;
            oncePane.Visible = !daily;
            dailyPane.Visible = daily;
            singleTab.BackColor = daily ? Color.White : Tint;
            singleTab.ForeColor = daily ? Ink : Accent;
            repeatTab.BackColor = daily ? Tint : Color.White;
            repeatTab.ForeColor = daily ? Accent : Ink;
            singleTab.AccessibleDescription = daily ? "" : "当前模式";
            repeatTab.AccessibleDescription = daily ? "当前模式" : "";
            OnEdit();
        }

        void LockFields(bool locked)
        {
            setup.Enabled = singleTab.Enabled = repeatTab.Enabled = preview.Enabled = !locked;
            weekday.Enabled = weekend.Enabled = login.Enabled = oncePane.Enabled = !locked;
            rooms.ReadOnly = locked;
            start.Visible = !locked && !editing;
            stop.Visible = locked;
            adjust.Visible = locked && daily && !busy;
            if (adjust.Visible) adjust.Focus();
        }

        DateTime SelectedDay
        {
            get { return firstDate.AddDays(Array.FindIndex(dates, d => d.Checked)); }
        }

        TimeSpan SelectedTime
        {
            get { return new TimeSpan(login.Value.Hour, login.Value.Minute, 0); }
        }

        void RefreshDates(DateTime local)
        {
            localClock.Text = "马来西亚时间   " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
            previousMinute = local.Hour * 60 + local.Minute;
            if (firstDate != local.Date)
            {
                var retain = firstDate == DateTime.MinValue ? local.Date.AddDays(2) : SelectedDay;
                firstDate = local.Date;
                string[] relative = { "今天", "明天", "后天" };
                for (int i = 0; i < dates.Length; i++)
                {
                    var day = firstDate.AddDays(i);
                    dates[i].Text = relative[i] + "   " + day.ToString("M月d日  ddd", Zh);
                    dates[i].AccessibleName = dates[i].Text;
                }
                if (retain < firstDate || retain > firstDate.AddDays(2)) retain = firstDate.AddDays(2);
                dates[(retain-firstDate).Days].Checked = true;
            }
            if (cancel == null) UpdateSlots();
            if (daily) UpdateNext(local);
        }

        void UpdateSlots()
        {
            var local = now();
            int chosen = Array.FindIndex(slots, b => b.Checked);
            for (int i = 0; i < slots.Length; i++)
            {
                bool available = SelectedDay != local.Date ||
                    local.Hour < Int32.Parse(Plan.Slots[i].Substring(0, 2), CultureInfo.InvariantCulture);
                slots[i].Enabled = available;
                slots[i].BackColor = available ? Color.White : Linen;
            }
            int first = Array.FindIndex(slots, s => s.Enabled);
            if (chosen < 0 || !slots[chosen].Enabled)
            {
                if (first >= 0) slots[first].Checked = true;
                else if (chosen >= 0) slots[chosen].Checked = false;
            }
            dateLabel.Text = first < 0 ? "今天的时段都已开始，请换一天" :
                first > 0 ? "灰色时段已开始" : "每次可选一个时段";
        }

        string RunSummary(DateTime run)
        {
            var target = Plan.Target(run);
            string slot = target.DayOfWeek == DayOfWeek.Saturday || target.DayOfWeek == DayOfWeek.Sunday
                ? weekend.Text : weekday.Text;
            return "下次登录  " + run.ToString("M月d日  HH:mm", Zh) + "\n使用时间  " +
                target.ToString("M月d日 ddd  ", Zh) + slot;
        }

        void UpdateNext(DateTime local)
        {
            nextLabel.Text = RunSummary(cancel == null ? Plan.NextRun(local, SelectedTime) : next);
        }

        void OnEdit()
        {
            if (building || editing || cancel != null) return;
            start.Text = daily ? (preview.Checked ? "启用每日查询" : "启用每日预约") :
                                 (preview.Checked ? "查询空位" : "提交预约");
            start.Enabled = daily || Array.Exists(slots, b => b.Checked && b.Enabled);
            if (daily) UpdateNext(now());
            Report(account.Text.Trim().Length == 0 || password.Text.Length == 0 || model.Text.Trim().Length == 0
                ? "首次使用，请先点右上角的「账号与验证码设置」。"
                : preview.Checked ? "只查空位，不会提交预约。" : "确认后，有空位就会提交预约。");
        }

        void Report(string message, bool problem = false)
        {
            status.ForeColor = problem ? Accent : Ink;
            status.Text = message;
            status.Cursor = message.Length > 54 ? Cursors.Hand : Cursors.Default;
        }

        void Missing(TextBox box, string message)
        {
            if (box != rooms) ShowSettings(true);
            box.Focus();
            Report(message, true);
        }

        bool Confirm(string details)
        {
            return MessageBox.Show(this, details, start.Text, MessageBoxButtons.OKCancel,
                MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }

        static string Confirmation(DateTime run, DateTime day, Plan request, Vision provider)
        {
            var info = request.Daily ? "每天 " + run.ToString("HH:mm", Zh) + " 登录（马来西亚时间）\n" +
                "工作日  " + request.Weekday + "    周末  " + request.Weekend + "\n首次使用  " :
                "使用时间  ";
            return info + day.ToString("yyyy年M月d日 ddd  ", Zh) + request.Slot(day) +
                "\n房间顺序  " + String.Join(" → ", request.Rooms) +
                "\n\n" + (request.Preview ? "只查空位，不会预约。" : "如有空位，将提交一次预约。") +
                "\n验证码图片会发给 " + provider.Url.IdnHost + "。" +
                (provider.Local ? "" : "远程服务可能保留图片。") +
                "\n学号和密码只提交给学校。请遵守学校的预约规则。";
        }

        async Task BeginRun()
        {
            if (busy || editing || cancel != null) return;
            DateTime local = now();
            if (firstDate != local.Date)
            {
                RefreshDates(local);
                Report("已经过了零点，请核对新的日期。", true);
                return;
            }
            if (account.Text.Trim().Length == 0) { Missing(account, "请填写学号。"); return; }
            if (password.Text.Length == 0) { Missing(password, "请填写学校密码。"); return; }
            if (model.Text.Trim().Length == 0) { Missing(model, "请填写视觉模型名称。"); return; }
            int index = Array.FindIndex(slots, b => b.Checked);
            if (!daily && index < 0) { Report("请换一天再选时段。", true); return; }
            try
            {
                string wd = daily ? weekday.Text : Plan.Slots[index];
                string we = daily ? weekend.Text : wd;
                plan = new Plan(rooms.Text, wd, we, preview.Checked, daily);
            }
            catch (Notice e) { Missing(rooms, e.Message); return; }
            try { vision = new Vision(url.Text, model.Text, key.Text); }
            catch (Notice e) { Missing(url, e.Message); return; }
            try
            {
                loginTime = SelectedTime;
                var run = daily ? Plan.NextRun(local, loginTime) : local;
                var day = daily ? Plan.Target(run) : SelectedDay;
                if (!daily) plan.CheckDate(day, local);
                var details = Confirmation(run, day, plan, vision);
                if (!confirm(details))
                { vision = null; return; }
                if (closing || IsDisposed) return;
                if (daily && now() >= run)
                    throw new Notice("确认期间已到登录时间，请重新核对下次执行日期。");
                cancel = new CancellationTokenSource();
                LockFields(true);
                if (daily) Schedule(run, "已启用。关闭程序会停止定时任务。");
                else await Execute(day);
            }
            catch (Notice e) { Reset(); Report(e.Message, true); }
            catch (Exception) { Reset(); Report("无法启动，请检查日期和设置。", true); }
        }

        void Schedule(DateTime run, string result)
        {
            next = run;
            adjust.Visible = true;
            nextLabel.Text = RunSummary(next);
            Report(result);
        }

        internal async Task Tick()
        {
            if (closing || busy || building) return;
            DateTime local = now();
            if (firstDate != local.Date || previousMinute != local.Hour * 60 + local.Minute)
                RefreshDates(local);
            if (cancel == null || !daily || local < next) return;
            if (!Plan.IsDue(local, next))
            {
                // After a long sleep, skip earlier days but keep today's run.
                next = local.Date.Add(loginTime);
                if (local < next)
                {
                    Schedule(next, "已跳过之前错过的日期，今天的定时仍然有效。");
                    return;
                }
            }
            await Execute(Plan.Target(next));
        }

        async Task<string> ContactSchool(DateTime day, Plan request, CancellationToken token)
        {
            using (var portal = new Portal(token))
            {
                string result;
                try
                {
                    await portal.Login(account.Text.Trim(), password.Text, vision, day, m => Report(m));
                    Report("正在检查预约记录和空位…");
                    result = await Booking.Run(portal, day, request, token);
                }
                catch (Notice error) { result = error.Message; }
                catch (OperationCanceledException) { result = "已停止或网络超时。若已提交，请到学校网站核实。"; }
                catch (Exception) { result = "未能完成请求，请检查学校网站和验证码服务。"; }
                if (!await portal.Logout()) result += " 未确认网站登出，本机会话已释放。";
                return result;
            }
        }

        async Task Execute(DateTime day)
        {
            busy = true;
            adjust.Visible = false;
            string result = "";
            try
            {
                plan.CheckDate(day, now());
                Report("正在读取学校登录页…");
                result = await run(day, plan, cancel.Token);
            }
            catch (Notice e) { result = e.Message; }
            catch (Exception) { result = "请检查网络连接及学校预约记录。"; }
            finally
            {
                busy = false;
                if (plan.Daily && !cancel.IsCancellationRequested && !closing)
                {
                    var following = Plan.NextRun(now(), loginTime);
                    if (following <= next) following = next.AddDays(1);
                    Schedule(following, result);
                }
                else
                {
                    Reset();
                    Report(result);
                    if (closing) Close();
                }
            }
        }

        void Reset()
        {
            if (cancel != null) cancel.Dispose();
            cancel = null;
            vision = null;
            LockFields(false);
            stop.Enabled = true;
            RefreshDates(now());
            OnEdit();
        }

        void Halt()
        {
            account.Clear();
            password.Clear();
            key.Clear();
            if (cancel != null) cancel.Cancel();
            if (busy) { stop.Enabled = false; Report("正在停止并尝试登出…"); }
            else { Reset(); Report("已清空学号、密码和密钥。已提交的预约不会撤销。"); }
        }

        void CloseSafely(object sender, FormClosingEventArgs args)
        {
            closing = true;
            args.Cancel = busy;
            clock.Stop();
            Halt();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) clock.Dispose();
            base.Dispose(disposing);
        }
    }
}
