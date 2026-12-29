using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace LibraryBooking
{
    internal sealed class Notice : Exception
    {
        public Notice(string message) : base(message) { }
    }

    internal sealed class Plan
    {
        public static readonly string[] Slots = {
            "09:00-11:00", "11:00-13:00", "13:00-15:00",
            "15:00-17:00", "17:00-19:00", "19:00-21:00"
        };
        public readonly string[] Rooms;
        public readonly string Weekday, Weekend;
        public readonly bool Preview, Daily;

        public Plan(string input, string weekday, string weekend, bool preview, bool daily)
        {
            Rooms = input.ToUpperInvariant().Split(new[] { ',', '，', ' ', '\t' },
                StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            if (Rooms.Length < 1 || Rooms.Length > 12 || Rooms.Any(r => !Regex.IsMatch(r, @"\AN[0-9]{3}\z")))
                throw new Notice("请填写 1 至 12 个房间号，例如 N201, N202。");
            if (!Slots.Contains(weekday) || !Slots.Contains(weekend))
                throw new Notice("请选择完整的两小时时段。");
            Weekday = weekday;
            Weekend = weekend;
            Preview = preview;
            Daily = daily;
        }

        public static DateTime Now { get { return DateTime.UtcNow.AddHours(8); } }
        public static readonly TimeSpan DefaultLogin = new TimeSpan(0, 1, 0);

        public static DateTime NextRun(DateTime local, TimeSpan login)
        {
            if (login < TimeSpan.Zero || login >= TimeSpan.FromDays(1) ||
                login.Ticks % TimeSpan.TicksPerMinute != 0)
                throw new Notice("请选择 00:00 至 23:59 之间的登录时间。");
            DateTime today = local.Date.Add(login);
            return today > local ? today : today.AddDays(1);
        }

        public static bool IsDue(DateTime local, DateTime next)
        {
            return local.Date == next.Date && local >= next;
        }
        public static DateTime Target(DateTime release) { return release.Date.AddDays(2); }
        public string Slot(DateTime day)
        {
            return day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday
                ? Weekend : Weekday;
        }

        public void CheckDate(DateTime day, DateTime current)
        {
            if (day.Date < current.Date || day.Date > current.Date.AddDays(2))
                throw new Notice("预约范围为马来西亚时间今天至后天。");
            if (day.Date == current.Date && current.Hour >= Int32.Parse(Slot(day).Substring(0, 2)))
                throw new Notice("所选时段已经开始，请重新选择。");
        }
    }

    internal sealed class Room
    {
        public readonly string Name, Id;
        public Room(string name, string id) { Name = name; Id = id; }
    }

    // Parse only the controls needed for an ordinary single-room reservation.
    // If a required section changes, stop instead of guessing.
    internal static class Markup
    {
        const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.Singleline |
                                   RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
        static Match Find(string html, string pattern)
        {
            return Regex.Match(html, pattern, Flags, Limit);
        }

        static IEnumerable<string> Tags(string html, string pattern)
        {
            return Regex.Matches(html, pattern, Flags, Limit).Cast<Match>().Select(m => m.Value);
        }

        public static string Attr(string tag, string name)
        {
            var m = Find(tag, @"\s" + Regex.Escape(name) + @"\s*=\s*(['""])(.*?)\1");
            return m.Success ? WebUtility.HtmlDecode(m.Groups[2].Value) : "";
        }

        static string Text(string raw)
        {
            return WebUtility.HtmlDecode(Regex.Replace(raw, "<[^>]*>", "", Flags, Limit)).Trim();
        }

        public static string LoginToken(string page)
        {
            var form = Tags(page, @"<form\b[^>]*>.*?</form\s*>")
                .FirstOrDefault(x => Attr(x, "id") == "login-form");
            if (form == null || (Attr(form, "action") != Portal.Base + "/authenticate" &&
                                 Attr(form, "action") != "/authenticate"))
                throw new Notice("登录表单发生变化，已停止。");
            var field = Tags(form, @"<input\b[^>]*>").FirstOrDefault(x => Attr(x,"name") == "_token");
            if (field == null || Attr(field, "value").Length == 0) throw new Notice("登录表单无效。");
            return Attr(field, "value");
        }

        public static Uri CaptchaUri(string page)
        {
            foreach (var image in Tags(page, @"<img\b[^>]*>"))
            {
                var src = Attr(image, "src");
                if (!src.Contains("/captcha/")) continue;
                var url = Portal.SchoolUri(src);
                if (url.AbsolutePath.StartsWith("/captcha/", StringComparison.Ordinal)) return url;
            }
            throw new Notice("学校页面没有可用的验证码。");
        }

        public static string BookingToken(string page, DateTime day)
        {
            if (!Tags(page, @"<input\b[^>]*>").Any(t => Attr(t,"id") == "booking_date"))
                throw new Notice("登录未通过或预约页面变化。请检查验证码和账号。");
            var dates = Find(page, @"window\.libraryDisabledDates\s*=\s*(\[[^;]*?\])");
            if (!dates.Success) throw new Notice("无法确认学校开放日期，已停止。");
            var closed = Wire.Json().Deserialize<string[]>(dates.Groups[1].Value);
            if (closed == null) throw new Notice("无法读取开放日历。");
            if (closed.Contains(Iso(day))) throw new Notice("学校日历显示所选日期关闭。");
            var token = Find(page, @"var\s+_token\s*=\s*['""]([^'""]+)['""]");
            if (!token.Success) throw new Notice("预约表单已变更，已停止。");
            return token.Groups[1].Value;
        }

        public static string Iso(DateTime day)
        {
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static List<Room> Options(string html, DateTime day, Plan plan)
        {
            var root = Find(html, @"<div\b[^>]*\sid\s*=\s*['""]silent_study_romm_tab['""][^>]*>");
            if (!root.Success) throw new Notice("找不到 Silent Study Room 列表。");
            int start = root.Index + root.Length, depth = 1;
            var found = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(html.Substring(start), @"</?div\b[^>]*>|<button\b[^>]*>", Flags, Limit))
            {
                string tag = m.Value;
                if (tag.StartsWith("</")) { if (--depth == 0) break; continue; }
                if (tag.StartsWith("<div", StringComparison.OrdinalIgnoreCase)) { depth++; continue; }
                string name = Attr(tag, "data-booking-room-name");
                if (!plan.Rooms.Contains(name) ||
                    !Regex.IsMatch(Attr(tag, "class"), @"(?:^|\s)booking-btn(?:\s|$)") ||
                    Attr(tag, "data-booking-date") != Iso(day) ||
                    Attr(tag, "data-booking-start-time") + "-" + Attr(tag, "data-booking-end-time") != plan.Slot(day) ||
                    Find(tag, @"\sdisabled(?=\s|=|/?>)").Success || Attr(tag, "aria-disabled") == "true")
                    continue;
                string id = Attr(tag, "data-booking-room-id");
                if (!Regex.IsMatch(id, @"\A[0-9]{1,12}\z") || (found.ContainsKey(name) && found[name] != id))
                    throw new Notice("房间编号不一致，已停止。");
                found[name] = id;
            }
            if (depth != 0) throw new Notice("空位页面不完整，已停止。");
            return plan.Rooms.Where(found.ContainsKey).Select(r => new Room(r, found[r])).ToList();
        }

        public static string Existing(string page, DateTime date)
        {
            var body = Find(page, @"<tbody\b[^>]*>(.*?)</tbody\s*>");
            if (!body.Success || Find(page, @"\bid\s*=\s*['""]login-form['""]").Success)
                throw new Notice("无法核实预约历史，已停止。");
            var rows = Tags(body.Groups[1].Value, @"<tr\b[^>]*>.*?</tr\s*>").ToList();
            if (rows.Count == 0 && body.Groups[1].Value.Trim().Length != 0)
                throw new Notice("预约历史结构已改变，请在学校网站核实。");
            foreach (string row in rows)
            {
                var cols = Tags(row, @"<td\b[^>]*>.*?</td\s*>").Select(Text).ToArray();
                if (cols.Length == 1 && Regex.IsMatch(cols[0], @"^No (data|record|booking)", Flags)) continue;
                DateTime parsed;
                if (cols.Length < 6 || !DateTime.TryParseExact(cols[3], "dd-MM-yyyy",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                    throw new Notice("无法识别历史记录，已停止。");
                if (parsed != date.Date || Regex.IsMatch(cols[5], @"^cancelled$|^canceled$", Flags)) continue;
                var name = Find(cols[2], @"^(N[0-9]{3})\s+\(.*Silent Study Room");
                string slot = Regex.Replace(cols[4], @"\s+", "");
                if (!name.Success || !Plan.Slots.Contains(slot) ||
                    !String.Equals(cols[5], "Upcoming", StringComparison.OrdinalIgnoreCase))
                    return "已有其他记录，请到学校网站确认";
                return name.Groups[1].Value + " " + slot;
            }
            return null;
        }
    }
}
