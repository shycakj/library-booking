using System;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Library Booking")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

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
        readonly Color ink = Color.FromArgb(23, 45, 58);
        readonly Color quiet = Color.FromArgb(72, 96, 109);
        readonly Color teal = Color.FromArgb(0, 102, 92);
        readonly Color paper = Color.FromArgb(243, 247, 248);
        readonly TextBox account, password, rooms, url, model, key;
        readonly ComboBox weekday, weekend;
        readonly DateTimePicker date;
        readonly CheckBox daily, preview;
        readonly Panel fields;
        readonly Button start, stop;
        readonly Label status, destination;
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        CancellationTokenSource cancel;
        DateTime next;
        Plan plan;
        Vision vision;
        bool busy, closing;

        Label Caption(Control parent, string text, int x, int y, int width, int height, Color color, float size, bool bold)
        {
            var label = new Label {
                Text = text, ForeColor = color, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
                Bounds = new Rectangle(x, y, width, height)
            };
            parent.Controls.Add(label);
            return label;
        }

        TextBox Field(string label, int x, int y, int width, bool secret)
        {
            Caption(fields, label, x, y, width, 24, quiet, 9, false);
            var box = new TextBox {
                AccessibleName = label, Bounds = new Rectangle(x, y + 28, width, 30),
                UseSystemPasswordChar = secret, MaxLength = 512, ShortcutsEnabled = true
            };
            box.Enter += delegate { box.SelectAll(); };
            fields.Controls.Add(box);
            return box;
        }

        ComboBox SlotBox(string label, int x)
        {
            Caption(fields, label, x, 215, 148, 24, quiet, 9, false);
            var box = new ComboBox {
                AccessibleName = label, Bounds = new Rectangle(x, 243, 148, 30),
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            box.Items.AddRange(Plan.Slots);
            box.SelectedIndex = 1;
            fields.Controls.Add(box);
            return box;
        }

        Button ActionButton(string name, int x, int width, bool primary)
        {
            var button = new Button {
                Text = name, Bounds = new Rectangle(x, 610, width, 42),
                BackColor = primary ? teal : Color.White, ForeColor = primary ? Color.White : ink,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = primary ? teal : Color.LightGray;
            Controls.Add(button);
            return button;
        }

        public Desktop()
        {
            Text = "Library Booking";
            Font = new Font("Microsoft YaHei UI", 10);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = paper;
            ForeColor = ink;
            ClientSize = new Size(704, 738);
            AutoScroll = true;
            Caption(this, "Library Booking", 26, 13, 375, 46, ink, 21, true);
            Caption(this, "静音自习室   /   马来西亚时间 UTC+8", 402, 23, 295, 30, teal, 10, true);
            Caption(this, "单账号预约     ·     关闭程序后不保留密码和密钥     ·     请只使用自己的账号", 29, 60, 650, 26, quiet, 9, false);
            fields = new Panel { Bounds = new Rectangle(26, 98, 652, 495), BackColor = Color.White };
            Controls.Add(fields);
            Caption(fields, "学校账号", 20, 10, 135, 29, teal, 11, true);
            Caption(fields, "eservices.xmu.edu.my", 177, 10, 380, 29, quiet, 9, false);
            account = Field("学号", 22, 44, 290, false);
            password = Field("密码", 330, 44, 300, true);
            Caption(fields, "预约偏好", 20, 112, 138, 31, teal, 11, true);
            daily = new CheckBox {
                Bounds = new Rectangle(178, 112, 452, 31),
                Text = "每天 00:00 登录，预约后天（需保持程序运行）"
            };
            fields.Controls.Add(daily);
            Caption(fields, "使用日期", 22, 149, 180, 24, quiet, 9, false);
            date = new DateTimePicker {
                Bounds = new Rectangle(22, 177, 185, 30), Format = DateTimePickerFormat.Custom,
                CustomFormat = "yyyy-MM-dd ddd", Value = Plan.Target(Plan.Now),
                MinDate = Plan.Now.Date, MaxDate = Plan.Target(Plan.Now)
            };
            fields.Controls.Add(date);
            rooms = Field("房间优先顺序，用逗号分隔，例如 N201, N202", 226, 149, 404, false);
            weekday = SlotBox("周一至周五", 22);
            weekend = SlotBox("周六、周日", 186);
            preview = new CheckBox { Text = "仅查询空位，不提交预约", Checked = true,
                Bounds = new Rectangle(356, 241, 278, 30), ForeColor = teal };
            fields.Controls.Add(preview);
            Caption(fields, "验证码识别", 20, 287, 146, 30, teal, 11, true);
            Caption(fields, "支持兼容 Chat Completions 的视觉模型", 177, 287, 447, 30, quiet, 9, false);
            url = Field("AI 接口完整地址", 22, 322, 608, false);
            url.Text = "http://127.0.0.1:11434/v1/chat/completions";
            model = Field("视觉模型名称", 22, 388, 290, false);
            key = Field("API 密钥（本机模型可留空）", 330, 388, 300, true);
            destination = Caption(fields, "", 20, 448, 614, 39, quiet, 9, false);
            start = ActionButton("查询空位", 26, 417, true);
            stop = ActionButton("停止并清空登录信息", 456, 222, false);
            status = Caption(this, "先填账号、房间和模型。建议先查询，确认无误后再取消勾选「仅查询」。",
                26, 659, 652, 64, ink, 10, false);
            daily.CheckedChanged += delegate { date.Enabled = !daily.Checked; UpdateText(); };
            preview.CheckedChanged += delegate { UpdateText(); };
            url.TextChanged += delegate { UpdateText(); };
            start.Click += async delegate { await BeginRun(); };
            stop.Click += delegate { Halt(); };
            FormClosing += CloseSafely;
            clock.Interval = 1000;
            clock.Tick += async delegate {
                if (!busy && cancel != null && Plan.Now >= next)
                {
                    clock.Stop();
                    await Execute(Plan.Target(Plan.Now));
                }
            };
            UpdateText();
            FitScreen();
            Shown += delegate { FitScreen(); };
        }

        void FitScreen()
        {
            int available = Screen.FromControl(this).WorkingArea.Height;
            if (Height > available) { Height = available; Top = Screen.FromControl(this).WorkingArea.Top; }
        }

        void UpdateText()
        {
            start.Text = (daily.Checked ? "启用每日" : "立即") + (preview.Checked ? "查询" : "预约");
            Uri u;
            if (!Uri.TryCreate(url.Text, UriKind.Absolute, out u) || u.Host.Length == 0)
                destination.Text = "填写你信任的完整接口地址。";
            else
                destination.Text = "验证码图片将发给 " + u.IdnHost + "。请确认你信任该服务。";
        }

        void Report(string message)
        {
            status.Text = message;
        }

        void RefreshDate()
        {
            date.MaxDate = Plan.Target(Plan.Now);
            date.MinDate = Plan.Now.Date;
        }

        async Task BeginRun()
        {
            if (busy || cancel != null) return;
            try
            {
                if (account.Text.Trim().Length == 0 || password.Text.Length == 0)
                    throw new Notice("请填写学校学号和密码。");
                plan = new Plan(rooms.Text, weekday.Text, weekend.Text, preview.Checked, daily.Checked);
                vision = new Vision(url.Text, model.Text, key.Text);
                if (!plan.Daily) plan.CheckDate(date.Value.Date, Plan.Now);
                string when = plan.Daily ? "每天零点处理后天的时段，按使用日期选择" :
                    Markup.Iso(date.Value) + "   " + plan.Slot(date.Value);
                string details = when + "\n房间顺序  " + String.Join(" → ", plan.Rooms) +
                    "\n工作日  " + plan.Weekday + "    周末  " + plan.Weekend +
                    "\n\n" + (plan.Preview ? "只查询，不提交预约。" : "有空位时会提交一次真实预约。") +
                    "\n验证码图片发给 " + vision.Url.IdnHost + "。" +
                    (vision.Local ? " 请确认模型在本机运行。" : " 远程服务可能保存图片。") +
                    "\n学校账号和密码只提交给学校。请确认学校允许这种使用方式。";
                if (MessageBox.Show(this, details, "确认运行", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                { vision = null; return; }
                cancel = new CancellationTokenSource();
                fields.Enabled = false;
                start.Enabled = false;
                if (plan.Daily) Schedule("已启用。请保持电脑唤醒、联网及窗口运行。");
                else await Execute(date.Value.Date);
            }
            catch (Notice error) { Report(error.Message); vision = null; RefreshDate(); }
            catch (Exception) { Report("无法启动，请检查日期及设置。"); Halt(); }
        }

        void Schedule(string result)
        {
            next = Plan.NextRun(Plan.Now);
            Report(result + "\n下次登录  " + next.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) +
                "   ·   使用日期  " + Markup.Iso(Plan.Target(next)) + "  " + plan.Slot(Plan.Target(next)));
            clock.Start();
        }

        async Task Execute(DateTime day)
        {
            busy = true;
            string result = "";
            bool loggedOut = true;
            try
            {
                plan.CheckDate(day, Plan.Now);
                Report("正在读取学校登录页…");
                using (var portal = new Portal(cancel.Token))
                {
                    try
                    {
                        await portal.Login(account.Text.Trim(), password.Text, vision, day, Report);
                        Report("正在核实预约历史和可用房间…");
                        result = await Booking.Run(portal, day, plan, cancel.Token);
                    }
                    catch (Notice error) { result = error.Message; }
                    catch (OperationCanceledException) { result = "已停止或网络超时。若已提交，请到学校网站核实。"; }
                    catch (Exception) { result = "访问学校或 AI 失败，或响应格式变化。请检查连接及学校预约历史。"; }
                    loggedOut = await portal.Logout();
                }
            }
            catch (Notice e) { result = e.Message; }
            catch (OperationCanceledException) { result = "已停止或网络超时。若已提交，请到学校网站核实。"; }
            catch (Exception) { result = "访问学校或 AI 失败，或响应格式变化。请检查连接及学校预约历史。"; }
            finally
            {
                busy = false;
                if (!loggedOut) result += " 未确认网站登出，本机会话已释放。";
                if (plan.Daily && !cancel.IsCancellationRequested && !closing) Schedule(result);
                else
                {
                    Report(result);
                    Reset();
                    if (closing) Close();
                }
            }
        }

        void Reset()
        {
            clock.Stop();
            if (cancel != null) cancel.Dispose();
            cancel = null;
            vision = null;
            fields.Enabled = true;
            start.Enabled = true;
            stop.Enabled = true;
            RefreshDate();
        }

        void Halt()
        {
            account.Clear();
            password.Clear();
            key.Clear();
            clock.Stop();
            if (cancel != null) cancel.Cancel();
            if (busy) { stop.Enabled = false; Report("正在停止并尝试登出…"); }
            else { Reset(); Report("已停止并清空学号、密码和密钥。已提交的预约不会撤销。"); }
        }

        void CloseSafely(object sender, FormClosingEventArgs args)
        {
            closing = true;
            args.Cancel = busy;
            Halt();
            if (!busy) clock.Dispose();
        }
    }
}
