using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LibraryBooking
{
    internal static class Wire
    {
        public static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = 8388608, RecursionLimit = 32 };
        }

        public static HttpClient Client(bool cookies)
        {
            var handler = new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = cookies, UseProxy = false,
                UseDefaultCredentials = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            return new HttpClient(handler) {
                Timeout = TimeSpan.FromSeconds(50), MaxResponseContentBufferSize = 8388608
            };
        }
    }

    internal sealed class Vision
    {
        public readonly Uri Url;
        readonly string model, key;
        public bool Local { get { return Url.Host == "127.0.0.1" || Url.Host == "[::1]"; } }

        public Vision(string url, string modelName, string apiKey)
        {
            Uri parsed;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out parsed) ||
                !String.IsNullOrEmpty(parsed.UserInfo + parsed.Query + parsed.Fragment) ||
                !parsed.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal))
                throw new Notice("请填写完整的 /chat/completions 地址，不要在地址里放密钥。");
            Url = parsed;
            if (Url.Scheme != "https" && !(Local && Url.Scheme == "http"))
                throw new Notice("远程 AI 仅支持 HTTPS。本机服务可用 http://127.0.0.1。");
            if (Url.Host == new Uri(Portal.Base).Host) throw new Notice("学校网站不能用作 AI 地址。");
            model = modelName.Trim();
            key = apiKey.Trim();
            if (String.IsNullOrEmpty(model)) throw new Notice("请输入你的视觉模型名称。");
            if (key.Any(Char.IsControl)) throw new Notice("API 密钥格式不正确。");
        }

        public string RequestBody(byte[] image, string type)
        {
            if (image.Length > 524288 || !IsImage(image, type))
                throw new Notice("图片格式或大小异常，未发送至 AI。");
            var parts = new object[] {
                new { type = "text", text = "Read only the printed letters and digits in this image. Preserve case. Return just the characters." },
                new { type = "image_url", image_url = new { url = "data:" + type + ";base64," + Convert.ToBase64String(image) } }
            };
            return Wire.Json().Serialize(new { model = model, messages = new[] { new { role = "user", content = parts } } });
        }

        static bool IsImage(byte[] data, string type)
        {
            if (data.Length < 12) return false;
            if (type == "image/png") return data.Take(8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10});
            if (type == "image/jpeg") return data[0] == 255 && data[1] == 216 && data[2] == 255;
            if (type == "image/gif") return Encoding.ASCII.GetString(data, 0, 4) == "GIF8";
            return type == "image/webp" && Encoding.ASCII.GetString(data, 0, 4) == "RIFF" &&
                Encoding.ASCII.GetString(data, 8, 4) == "WEBP";
        }

        public static string Parse(string json)
        {
            var result = Wire.Json().Deserialize<Reply>(json);
            string answer = result != null && result.choices != null && result.choices.Length == 1 &&
                result.choices[0] != null && result.choices[0].message != null ?
                (result.choices[0].message.content ?? "").Trim() : "";
            if (!Regex.IsMatch(answer, @"\A[A-Za-z0-9]{3,8}\z"))
                throw new Notice("AI 未返回可用的验证码，未提交账号密码。");
            return answer;
        }
        public sealed class Reply { public Choice[] choices { get; set; } }
        public sealed class Choice { public Message message { get; set; } }
        public sealed class Message { public string content { get; set; } }

        public async Task<string> Read(byte[] image, string type, CancellationToken cancel)
        {
            using (var client = Wire.Client(false))
            using (var req = new HttpRequestMessage(HttpMethod.Post, Url))
            {
                if (key.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Content = new StringContent(RequestBody(image, type), Encoding.UTF8, "application/json");
                using (var response = await client.SendAsync(req, cancel))
                {
                    if (response.StatusCode != HttpStatusCode.OK)
                        throw new Notice("AI 服务未接受请求。请核对模型、地址与密钥。");
                    return Parse(await response.Content.ReadAsStringAsync());
                }
            }
        }
    }

    internal interface IPortal
    {
        Task<string> History(DateTime day);
        Task<List<Room>> Available(DateTime day, Plan plan);
        Task Submit(DateTime day, string slot, Room room);
    }

    internal static class Booking
    {
        public static async Task<string> Run(IPortal site, DateTime day, Plan plan, CancellationToken cancel)
        {
            string prefix = Markup.Iso(day) + "  ";
            var previous = await site.History(day);
            if (previous != null) return prefix + previous + "。未重复提交。";
            var options = await site.Available(day, plan);
            if (options.Count == 0) return prefix + plan.Slot(day) + "，所选房间均无空位。";
            if (plan.Preview) return prefix + plan.Slot(day) + " 可选 " +
                String.Join("、", options.Select(r => r.Name)) + "。仅查询，未预约。";
            cancel.ThrowIfCancellationRequested();
            var chosen = options.First();
            // A timeout may follow a successful write. Never replay a submission.
            try { await site.Submit(day, plan.Slot(day), chosen); }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) { }
            try
            {
                var saved = await site.History(day);
                if (saved == chosen.Name + " " + plan.Slot(day)) return prefix + "已核实  " + saved;
                if (saved != null) return prefix + "历史显示 " + saved + "，请核对。";
            }
            catch (Exception) { /* No sensitive exception details in the UI. */ }
            throw new Notice("已尝试提交，但未能在历史中核实。请先到学校网站查看，不会自动重发。");
        }
    }

    internal sealed class Portal : IDisposable, IPortal
    {
        public const string Base = "https://eservices.xmu.edu.my";
        const string Page = "/space-booking/library-space-booking";
        const string Log = "/space-booking/library-space-history";
        readonly HttpClient school;
        readonly CancellationToken cancel;
        string token;
        bool sentLogin;

        public Portal(CancellationToken cancel)
        {
            this.cancel = cancel;
            school = Wire.Client(true);
            school.DefaultRequestHeaders.UserAgent.ParseAdd("LibraryBooking/1.0");
        }

        public static Uri SchoolUri(string path)
        {
            var uri = new Uri(new Uri(Base), path);
            if (uri.Scheme != "https" || uri.Host != new Uri(Base).Host ||
                uri.Port != 443 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                throw new Notice("学校页面指向其他站点，已停止。");
            return uri;
        }

        static void Success(HttpResponseMessage response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
                throw new Notice("学校未接受请求，请稍后在网站查看。");
        }

        async Task<string> Get(string path, bool ajax)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, SchoolUri(path)))
            {
                if (ajax) req.Headers.Add("X-Requested-With", "XMLHttpRequest");
                using (var response = await school.SendAsync(req, cancel))
                {
                    Success(response);
                    return await response.Content.ReadAsStringAsync();
                }
            }
        }

        public async Task Login(string id, string password, Vision ai, DateTime day, Action<string> report)
        {
            string page = await Get("/", false);
            string csrf = Markup.LoginToken(page);
            var imageUrl = Markup.CaptchaUri(page);
            string answer;
            using (var response = await school.GetAsync(imageUrl, cancel))
            {
                Success(response);
                var type = response.Content.Headers.ContentType;
                if (type == null) throw new Notice("验证码格式缺失。");
                report("正在用指定的视觉模型读取验证码…");
                answer = await ai.Read(await response.Content.ReadAsByteArrayAsync(), type.MediaType, cancel);
            }
            report("正在登录并核实开放日期…");
            using (var form = new FormUrlEncodedContent(new Dictionary<string,string> {
                { "_token", csrf }, { "campus-id", id }, { "password", password }, { "captcha", answer }
            }))
            {
                sentLogin = true;
                using (var r = await school.PostAsync(SchoolUri("/authenticate"), form, cancel))
                {
                    int code = (int)r.StatusCode;
                    if (code == 301 || code == 302 || code == 303)
                    {
                        if (r.Headers.Location == null) throw new Notice("学校未返回有效页面。");
                        SchoolUri(r.Headers.Location.ToString());
                    }
                    else Success(r);
                }
            }
            token = Markup.BookingToken(await Get(Page, false), day);
        }

        public async Task<string> History(DateTime day)
        {
            return Markup.Existing(await Get(Log, false), day);
        }

        public async Task<List<Room>> Available(DateTime day, Plan plan)
        {
            var json = await Get(Page + "?bookingDate=" + Markup.Iso(day), true);
            var result = Wire.Json().Deserialize<Dictionary<string,object>>(json);
            if (result == null || !result.ContainsKey("html") || !(result["html"] is string))
                throw new Notice("空位响应格式异常。");
            return Markup.Options((string)result["html"], day, plan);
        }

        public async Task Submit(DateTime day, string slot, Room room)
        {
            cancel.ThrowIfCancellationRequested();
            if (day.Date < Plan.Now.Date || day.Date > Plan.Now.Date.AddDays(2) ||
                (day.Date == Plan.Now.Date && Plan.Now.Hour >= Int32.Parse(slot.Substring(0,2))))
                throw new Notice("提交前日期或时段已失效，未预约。");
            using (var req = new HttpRequestMessage(HttpMethod.Post, SchoolUri("/space-booking/book-library-room")))
            {
                req.Headers.Add("X-Requested-With", "XMLHttpRequest");
                req.Headers.Referrer = SchoolUri(Page);
                req.Content = new FormUrlEncodedContent(new Dictionary<string,string> {
                    { "_token", token }, { "bookingRoomId", room.Id }, { "bookingDate", Markup.Iso(day) },
                    { "bookingStartTime", slot.Split('-')[0] }, { "bookingEndTime", slot.Split('-')[1] }
                });
                using (var r = await school.SendAsync(req, cancel))
                {
                    // The authenticated history, not the response code, decides success.
                }
            }
        }

        public async Task<bool> Logout()
        {
            if (!sentLogin) return true;
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                using (var r = await school.GetAsync(SchoolUri("/logout"), timeout.Token))
                {
                    int code = (int)r.StatusCode;
                    if (code == 302 || code == 303)
                        return r.Headers.Location != null && SchoolUri(r.Headers.Location.ToString()).AbsolutePath == "/";
                    return code == 200 && (await r.Content.ReadAsStringAsync()).Contains("login-form");
                }
            }
            catch (Exception) { return false; }
        }

        public void Dispose() { school.Dispose(); }
    }
}
