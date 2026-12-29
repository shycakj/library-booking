using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LibraryBooking
{
    internal sealed class Fake : IPortal
    {
        public string Before, After;
        public bool Timeout;
        public int Sends, Reads;
        public List<Room> Rooms = new List<Room> { new Room("N202","2"), new Room("N201","1") };
        public Task<string> History(DateTime day) { return Task.FromResult(Reads++ == 0 ? Before : After); }
        public Task<List<Room>> Available(DateTime day, Plan plan) { return Task.FromResult(Rooms); }
        public Task Submit(DateTime day, string slot, Room room)
        {
            Sends++;
            if (Timeout) throw new HttpRequestException();
            return Task.FromResult(0);
        }
    }

    internal static class Tests
    {
        static int count;
        static readonly DateTime Day = new DateTime(2030,1,7);
        static readonly Plan Real = new Plan("N202, N201", "11:00-13:00", "09:00-11:00", false, false);
        static void Check(bool value, string name)
        {
            if (!value) throw new Exception("Failed: " + name);
            count++;
        }

        static void Block(Action action, string name)
        {
            try { action(); }
            catch (Notice) { count++; return; }
            throw new Exception("Expected refusal: " + name);
        }

        static string Button(string room, string id, string extra)
        {
            return "<button class='booking-btn' data-booking-room-name='" + room +
                "' data-booking-room-id='" + id + "' data-booking-date='2030-01-07' " +
                "data-booking-start-time='11:00' data-booking-end-time='13:00' " + extra + "></button>";
        }
        static string Options(string inner)
        {
            return "<div id='silent_study_romm_tab'><div>" + inner + "</div></div>" + Button("N202", "8", "");
        }
        static string Run(Fake f, Plan p)
        {
            return Booking.Run(f, Day, p, CancellationToken.None).GetAwaiter().GetResult();
        }

        [STAThread]
        public static int Main()
        {
            Check(Plan.Target(new DateTime(2029,12,31)) == new DateTime(2030,1,2), "new year");
            Check(Plan.NextRun(Day.AddHours(23)) == Day.AddDays(1), "next midnight");
            Check(Real.Slot(Day) == "11:00-13:00", "weekday");
            Check(Real.Slot(Day.AddDays(-1)) == "09:00-11:00", "weekend");
            Block(() => Real.CheckDate(Day.AddDays(3),Day), "unreleased");
            Block(() => Real.CheckDate(Day,Day.AddHours(12)), "passed");
            Block(() => new Plan("N201/xyz",Real.Weekday, Real.Weekend, false, false), "room format");
            Block(() => new Plan("N201","03:00-05:00", Real.Weekend, false, false), "slot format");
            Check(Portal.SchoolUri("/authenticate").Host == new Uri(Portal.Base).Host, "school");
            Block(() => Portal.SchoolUri("//third-party.invalid/"), "redirect");
            Block(() => Portal.SchoolUri("https://other.invalid/captcha/abc"), "off site");
            Block(() => Portal.SchoolUri("http://eservices.xmu.edu.my/"), "no downgrade");
            Block(() => Portal.SchoolUri("https://eservices.xmu.edu.my:444/"), "nonstandard port");
            string page = "<form id='login-form' action='/authenticate'><input name='_token' value='test'></form>";
            Check(Markup.LoginToken(page) == "test", "form token");
            Check(Markup.CaptchaUri("<img src='/captcha/v?x=1&amp;y=2'>").Query == "?x=1&y=2", "image");
            Block(() => Markup.LoginToken(page.Replace("/authenticate", "https://other.invalid")), "bad action");
            string calendar = "<input id='booking_date'>window.libraryDisabledDates = []; var _token = 'b';";
            Check(Markup.BookingToken(calendar, Day) == "b", "calendar");
            Block(() => Markup.BookingToken(calendar.Replace("[]","[\"2030-01-07\"]"),Day), "closed");
            Block(() => Markup.BookingToken("maintenance",Day), "no form");
            string one = Button("N201","1","");
            string two = Button("N202","2","");
            var available = Markup.Options(Options(one + two + two), Day, Real);
            Check(available.Count == 2 && available.First().Name == "N202", "order and duplicates");
            Check(Markup.Options(Options(one + Button("N202","2","disabled")), Day, Real).Single().Name == "N201", "fallback");
            Check(Markup.Options(Options(two.Replace("11:00","13:00")), Day, Real).Count == 0, "wrong slot");
            Check(Markup.Options(Options(two.Replace("01-07","01-08")), Day, Real).Count == 0, "wrong date");
            Block(() => Markup.Options(Options(two + Button("N202","9","")), Day, Real), "inconsistent IDs");
            Block(() => Markup.Options("<div></div>", Day, Real), "missing inventory");
            Block(() => Markup.Existing("<html>oops</html>", Day), "missing history");
            string history = "<table><tbody><tr><td>x</td><td>x</td><td>N202 (L2 - Silent Study Room)</td>" +
                "<td>07-01-2030</td><td>11:00 - 13:00</td><td>Upcoming</td></tr></tbody></table>";
            Check(Markup.Existing(history, Day) == "N202 11:00-13:00", "matching booking");
            Check(Markup.Existing(history.Replace("Upcoming","Cancelled"), Day) == null, "cancelled");
            Check(Markup.Existing(history.Replace("Upcoming","Pending"), Day) != "N202 11:00-13:00", "pending");
            Block(() => Markup.Existing(history.Replace("07-01-2030","unknown"), Day), "invalid date");
            var v = new Vision("http://127.0.0.1:1234/v1/chat/completions","vision","fake-secret");
            Check(v.Local, "loopback");
            string body = v.RequestBody(new byte[] {137,80,78,71,13,10,26,10,0,0,0,0}, "image/png");
            Check(body.Contains("iVBOR") && !body.Contains("fake-secret") && !body.Contains("password")
                  && !body.Contains("campus-id") && !body.Contains(Portal.Base), "isolated image body");
            Block(() => new Vision("http://example.invalid/v1/chat/completions","test",""), "http");
            Block(() => new Vision("https://example.invalid/v1/chat/completions?key=x","test",""), "url key");
            Block(() => new Vision("https://user@example.invalid/v1/chat/completions","test",""), "userinfo");
            Block(() => v.RequestBody(new byte[9],"text/plain"), "content type");
            Block(() => v.RequestBody(new byte[128],"image/png"), "image signature");
            Block(() => v.RequestBody(new byte[600000],"image/png"), "image cap");
            Check(Vision.Parse("{\"choices\":[{\"message\":{\"content\":\"Ab12\"}}]}") == "Ab12", "image answer");
            Block(() => Vision.Parse("{\"choices\":[{\"message\":{\"content\":\"not a code\"}}]}"), "model prose");
            var existing = new Fake { Before="N202 11:00-13:00" };
            Run(existing, Real);
            Check(existing.Sends == 0 && existing.Reads == 1, "existing reservation");
            var empty = new Fake { Rooms = new List<Room>() };
            Run(empty, Real);
            Check(empty.Sends == 0, "no availability");
            var preview = new Fake();
            Run(preview,new Plan("N201",Real.Weekday,Real.Weekend,true,false));
            Check(preview.Sends == 0, "preview");
            var good = new Fake { After="N202 11:00-13:00" };
            Check(Run(good,Real).Contains("已核实") && good.Sends == 1 && good.Reads == 2, "verified");
            var timeout = new Fake { Timeout=true, After="N202 11:00-13:00" };
            Check(Run(timeout,Real).Contains("已核实") && timeout.Sends == 1, "timeout committed");
            var uncertain = new Fake { Timeout=true };
            Block(() => Run(uncertain, Real), "timeout empty");
            Check(uncertain.Sends == 1, "never retry");
            var mismatch = new Fake { After="N201 11:00-13:00" };
            Check(!Run(mismatch,Real).Contains("已核实") && mismatch.Sends == 1, "mismatch");
            var stopped = new Fake();
            try { Booking.Run(stopped,Day,Real,new CancellationToken(true)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            Check(stopped.Sends == 0, "stop before write");
            Application.EnableVisualStyles();
            using (var app = new Desktop())
            {
                var panel = app.Controls.OfType<Panel>().Single();
                Check(panel.Controls.OfType<CheckBox>().Single(c => c.Text.Contains("仅查询")).Checked, "preview by default");
                Check(panel.Controls.OfType<TextBox>().Count(c => c.UseSystemPasswordChar && c.Text.Length == 0) == 2,
                    "masked and blank keys");
                Check(app.Controls.OfType<Button>().Count() == 2, "desktop actions");
            }
            Console.WriteLine("PASS {0} offline checks", count);
            return 0;
        }
    }
}
