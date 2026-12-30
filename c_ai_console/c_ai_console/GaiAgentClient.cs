using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace c_ai_console
{
    /// <summary>
    /// C.ai（GSS GaiAgent）用戶端：
    ///   1. caiiam OIDC 授權碼 + PKCE，透過 Windows SSO（Kerberos/NTLM）自動登入
    ///   2. GaiAgentApi 建立對話、取得 DirectLine 連線資訊
    ///   3. DirectLine（polling）送出訊息、接收回覆
    /// </summary>
    public class GaiAgentClient : IDisposable
    {
        public string Host { get; }
        public string BotId { get; }

        public string UserName { get; private set; }
        public string BotName { get; private set; }
        public string ConversationId { get; private set; }   // GaiAgent 的對話 id

        private const string ClientId = "GaiAgent";
        private const string Scope = "openid offline_access gai_agent botbuilder";

        private readonly HttpClient _http;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        // 由 /GaiAgent/api/config 取得
        private string _iamUrl, _apiUrl, _clientSecret;

        // IAM token
        private string _accessToken, _refreshToken;
        private DateTime _accessTokenExpires;

        // DirectLine
        private string _dlBase, _dlToken, _dlConversationId, _dlUserId, _watermark;
        private DateTime _dlTokenExpires;

        public GaiAgentClient(string host = "https://arc-gssai.arcadyan.com.tw", string botId = "erpkm0903")
        {
            Host = host.TrimEnd('/');
            BotId = botId;
            var handler = new HttpClientHandler
            {
                UseDefaultCredentials = true,        // 自動帶目前 Windows 登入者身分（Negotiate/NTLM）
                AllowAutoRedirect = false,           // 自己處理轉址，才能從 Location 取出授權碼
                CookieContainer = new CookieContainer(),
                UseCookies = true,
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        // ================================================================
        // 1. 身分驗證
        // ================================================================

        /// <summary>以目前 Windows 身分登入 C.ai，取得 access_token。</summary>
        public async Task LoginAsync()
        {
            await LoadConfigAsync();

            string verifier = Base64Url(RandomBytes(32));
            string challenge;
            using (var sha = SHA256.Create())
                challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            string redirectUri = Host + "/GaiAgent";
            string state = Guid.NewGuid().ToString("N");

            string url = _iamUrl + "/oidc/Authorize?client_id=" + ClientId +
                         "&response_type=code&scope=" + Uri.EscapeDataString(Scope) +
                         "&redirect_uri=" + Uri.EscapeDataString(redirectUri) +
                         "&state=" + state +
                         "&code_challenge=" + challenge + "&code_challenge_method=S256";

            string code = null;
            bool ssoPosted = false;
            for (int i = 0; i < 12 && code == null; i++)
            {
                using (var resp = await _http.GetAsync(url))
                {
                    if (IsRedirect(resp.StatusCode))
                    {
                        url = Resolve(url, resp.Headers.Location);
                        code = GetQuery(url, "code");
                        continue;
                    }

                    string html = await resp.Content.ReadAsStringAsync();
                    if (resp.StatusCode == HttpStatusCode.OK && url.IndexOf("/Auth/Login", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (ssoPosted)
                            throw new Exception("Windows SSO 登入失敗（被導回登入頁）。請確認電腦已登入公司網域。");
                        // 登入頁：送出「Windows 登入」表單
                        url = await PostWindowsSsoAsync(url, html);
                        ssoPosted = true;
                        code = GetQuery(url, "code");
                        continue;
                    }
                    throw new Exception("登入流程發生非預期回應: " + (int)resp.StatusCode + " " + url);
                }
            }
            if (code == null) throw new Exception("沒有取得授權碼 (code)");

            var form = new Dictionary<string, string>
            {
                { "grant_type", "authorization_code" },
                { "code", code },
                { "redirect_uri", redirectUri },
                { "client_id", ClientId },
                { "client_secret", _clientSecret },
                { "code_verifier", verifier },
            };
            await RequestTokenAsync(form);

            var claims = DecodeJwt(_accessToken);
            UserName = Str(claims, "username") ?? Str(claims, "name");
        }

        private async Task<string> PostWindowsSsoAsync(string loginUrl, string html)
        {
            var mToken = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]*)\"");
            var mAction = Regex.Match(html, "action=\"(/[^\"]*/Auth/SSO/Windows[^\"]*)\"");
            if (!mAction.Success) throw new Exception("登入頁找不到 Windows 登入");

            string action = WebUtility.HtmlDecode(mAction.Groups[1].Value);
            var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                { "__RequestVerificationToken", mToken.Success ? WebUtility.HtmlDecode(mToken.Groups[1].Value) : "" }
            });
            // 伺服器回 401 + WWW-Authenticate: Negotiate/NTLM，HttpClientHandler 會自動以 Windows 身分重送
            using (var resp = await _http.PostAsync(Resolve(loginUrl, new Uri(action, UriKind.Relative)), content))
            {
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                    throw new Exception("Windows 驗證被拒絕 (401)。請確認是以網域帳號登入 Windows。");
                if (!IsRedirect(resp.StatusCode))
                    throw new Exception("Windows SSO 非預期回應: " + (int)resp.StatusCode);
                return Resolve(loginUrl, resp.Headers.Location);
            }
        }

        private async Task RefreshAccessTokenAsync()
        {
            await RequestTokenAsync(new Dictionary<string, string>
            {
                { "grant_type", "refresh_token" },
                { "refresh_token", _refreshToken },
                { "client_id", ClientId },
                { "client_secret", _clientSecret },
            });
        }

        private async Task RequestTokenAsync(Dictionary<string, string> form)
        {
            using (var resp = await _http.PostAsync(_iamUrl + "/oidc/Token", new FormUrlEncodedContent(form)))
            {
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) throw new Exception("取得 token 失敗: " + (int)resp.StatusCode + " " + body);
                var t = _json.Deserialize<Dictionary<string, object>>(body);
                _accessToken = Str(t, "access_token");
                _refreshToken = Str(t, "refresh_token") ?? _refreshToken;
                int exp = Convert.ToInt32(t.ContainsKey("expires_in") ? t["expires_in"] : 3600);
                _accessTokenExpires = DateTime.UtcNow.AddSeconds(exp - 120);
            }
        }

        private async Task EnsureAccessTokenAsync()
        {
            if (_accessToken == null) throw new InvalidOperationException("尚未登入");
            if (DateTime.UtcNow < _accessTokenExpires) return;
            try { await RefreshAccessTokenAsync(); }
            catch { await LoginAsync(); }       // refresh 失敗就重新 SSO（使用者無感）
        }

        private async Task LoadConfigAsync()
        {
            if (_iamUrl != null) return;
            var cfg = await GetJsonAsync(Host + "/GaiAgent/api/config", null);
            var iam = (Dictionary<string, object>)cfg["caiIam"];
            _iamUrl = Str(iam, "url").TrimEnd('/');
            _clientSecret = Str(iam, "clientSecret");
            _apiUrl = Str(cfg, "apiUrl").TrimEnd('/');
        }

        // ================================================================
        // 2. GaiAgentApi：Bot 資訊、建立對話、取得 DirectLine
        // ================================================================

        /// <summary>
        /// 建立新的對話並連上 DirectLine，再送出「使用者加入」事件。
        /// Bot 會回一張問候卡片（範例問題），透過 onGreeting 傳回；不處理的話，第一個問題會被當成觸發問候而得不到回答。
        /// </summary>
        public async Task StartConversationAsync(string title, Action<BotActivity> onGreeting = null)
        {
            await EnsureAccessTokenAsync();
            if (BotName == null)
            {
                var bot = await GetJsonAsync(_apiUrl + "/Api/Bots/" + BotId, _accessToken);
                BotName = Str(bot, "name") ?? BotId;
            }
            var conv = await SendJsonAsync(HttpMethod.Post, _apiUrl + "/Api/Bots/" + BotId + "/Conversation",
                                           _accessToken, new Dictionary<string, object> { { "name", title } });
            ConversationId = Str(conv, "id");
            _watermark = null;
            await ConnectDirectLineAsync();
            await JoinAsync(onGreeting);
        }

        /// <summary>
        /// 同網頁版 DIRECT_LINE/CONNECT_FULFILLED 時的 addMembers：送 conversationUpdate（membersAdded），
        /// 並等候 Bot 的問候訊息（最多 waitSeconds 秒）。
        /// </summary>
        private async Task JoinAsync(Action<BotActivity> onGreeting, int waitSeconds = 10)
        {
            var activity = new Dictionary<string, object>
            {
                { "type", "conversationUpdate" },
                { "from", new Dictionary<string, object> { { "id", _dlUserId }, { "name", UserName } } },
                { "membersAdded", new object[] { new Dictionary<string, object> { { "id", _dlUserId }, { "name", UserName } } } },
            };
            await SendJsonAsync(HttpMethod.Post, _dlBase + "/conversations/" + _dlConversationId + "/activities", _dlToken, activity);

            DateTime start = DateTime.UtcNow;
            while ((DateTime.UtcNow - start).TotalSeconds < waitSeconds)
            {
                await Task.Delay(500);
                foreach (var a in await PollAsync())
                {
                    if (a.Type != "message") continue;
                    onGreeting?.Invoke(a);
                    return;
                }
            }
        }

        private async Task ConnectDirectLineAsync()
        {
            await EnsureAccessTokenAsync();
            var dl = await SendJsonAsync(HttpMethod.Post,
                _apiUrl + "/Api/Bots/" + BotId + "/Conversation/" + ConversationId, _accessToken, null);
            string url = Str(dl, "url").TrimEnd('/');
            _dlToken = Str(dl, "accessToken");
            _dlUserId = Str(dl, "userId");
            UserName = Str(dl, "userName") ?? UserName;
            // 依 gss-webchat.js 規則：domain = {url}/directline/{botId}
            _dlBase = (url.EndsWith("/directline") ? url : url + "/directline") + "/" + BotId;

            var start = await SendJsonAsync(HttpMethod.Post, _dlBase + "/conversations", _dlToken, null);
            _dlConversationId = Str(start, "conversationId");
            _dlToken = Str(start, "token") ?? _dlToken;
            int exp = start.ContainsKey("expires_in") ? Convert.ToInt32(start["expires_in"]) : 1800;
            _dlTokenExpires = DateTime.UtcNow.AddSeconds(exp - 180);
        }

        private async Task EnsureDirectLineAsync()
        {
            if (_dlToken == null) throw new InvalidOperationException("尚未建立對話");
            if (DateTime.UtcNow >= _dlTokenExpires) await ConnectDirectLineAsync(); // 重新取 token，沿用同一個對話
        }

        // ================================================================
        // 3. DirectLine：送出、接收
        // ================================================================

        public async Task SendMessageAsync(string text)
        {
            await EnsureDirectLineAsync();
            var activity = new Dictionary<string, object>
            {
                { "type", "message" },
                { "from", new Dictionary<string, object> { { "id", _dlUserId }, { "name", UserName } } },
                { "locale", "zh-TW" },
                { "text", text },
            };
            await SendJsonAsync(HttpMethod.Post, _dlBase + "/conversations/" + _dlConversationId + "/activities", _dlToken, activity);
        }

        /// <summary>取得自上次以來的新活動（排除自己送出的）。</summary>
        public async Task<List<BotActivity>> PollAsync()
        {
            await EnsureDirectLineAsync();
            string url = _dlBase + "/conversations/" + _dlConversationId + "/activities" +
                         (_watermark != null ? "?watermark=" + Uri.EscapeDataString(_watermark) : "");
            var d = await GetJsonAsync(url, _dlToken);
            _watermark = Str(d, "watermark") ?? _watermark;

            var list = new List<BotActivity>();
            foreach (Dictionary<string, object> a in AsList(d.ContainsKey("activities") ? d["activities"] : null))
            {
                var from = a.ContainsKey("from") ? a["from"] as Dictionary<string, object> : null;
                if (from != null && Str(from, "id") == _dlUserId) continue;
                list.Add(BotActivity.From(a));
            }
            return list;
        }

        /// <summary>
        /// 送出問題並等待完整回覆。onActivity 每收到一個活動就呼叫一次。
        /// 結束條件：
        ///   1. 收到帶 suggestedActions（評分按鈕）的訊息 → 立即結束
        ///   2. 收到訊息後沒有再收到 typing → quietSeconds 秒後結束（例如問候卡片）
        ///   3. 訊息後又收到 typing（例如「搜尋中，請稍等」之後 AI 還在產生答案）→ 最多再等 typingWaitSeconds 秒
        /// </summary>
        public async Task AskAsync(string text, Action<BotActivity> onActivity,
                                   int quietSeconds = 4, int typingWaitSeconds = 90, int timeoutSeconds = 180,
                                   CancellationToken ct = default(CancellationToken))
        {
            await SendMessageAsync(text);
            bool gotMessage = false, typingAfterMessage = false;
            DateTime last = DateTime.UtcNow, start = DateTime.UtcNow;
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(500, ct);
                var acts = await PollAsync();
                foreach (var a in acts)
                {
                    onActivity(a);
                    last = DateTime.UtcNow;
                    if (a.Type == "message")
                    {
                        gotMessage = true;
                        typingAfterMessage = false;
                        if (a.SuggestedActions.Count > 0) return;
                    }
                    else if (a.Type == "typing")
                    {
                        typingAfterMessage = true;
                    }
                }
                int wait = typingAfterMessage ? typingWaitSeconds : quietSeconds;
                if (gotMessage && (DateTime.UtcNow - last).TotalSeconds >= wait) return;
                if ((DateTime.UtcNow - start).TotalSeconds >= timeoutSeconds) throw new TimeoutException("等待回覆逾時");
            }
        }

        // ================================================================
        // HTTP / JSON 工具
        // ================================================================

        private async Task<Dictionary<string, object>> GetJsonAsync(string url, string bearer)
        {
            return await SendJsonAsync(HttpMethod.Get, url, bearer, null);
        }

        private async Task<Dictionary<string, object>> SendJsonAsync(HttpMethod method, string url, string bearer, object body)
        {
            using (var req = new HttpRequestMessage(method, url))
            {
                if (bearer != null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
                if (body != null) req.Content = new StringContent(_json.Serialize(body), Encoding.UTF8, "application/json");
                else if (method != HttpMethod.Get) req.Content = new StringContent("", Encoding.UTF8);
                using (var resp = await _http.SendAsync(req))
                {
                    string s = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                        throw new HttpRequestException(method + " " + url + " -> " + (int)resp.StatusCode + " " + Trim(s, 300));
                    if (string.IsNullOrWhiteSpace(s)) return new Dictionary<string, object>();
                    return _json.Deserialize<Dictionary<string, object>>(s);
                }
            }
        }

        private static bool IsRedirect(HttpStatusCode c)
        {
            int n = (int)c; return n >= 300 && n < 400;
        }

        private static string Resolve(string baseUrl, Uri location)
        {
            if (location == null) throw new Exception("轉址缺少 Location");
            return location.IsAbsoluteUri ? location.ToString() : new Uri(new Uri(baseUrl), location).ToString();
        }

        private static string GetQuery(string url, string key)
        {
            var m = Regex.Match(url, "[?&]" + key + "=([^&#]*)");
            return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null;
        }

        private static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return b;
        }

        private static string Base64Url(byte[] b)
        {
            return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private Dictionary<string, object> DecodeJwt(string jwt)
        {
            string p = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            p += new string('=', (4 - p.Length % 4) % 4);
            return _json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(p)));
        }

        internal static IEnumerable<object> AsList(object o)
        {
            if (o is System.Collections.IEnumerable e && !(o is string) && !(o is Dictionary<string, object>))
                foreach (var x in e) yield return x;
        }

        internal static string Str(Dictionary<string, object> d, string k)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : null;
        }

        private static string Trim(string s, int n) { return s.Length <= n ? s : s.Substring(0, n) + "..."; }

        public void Dispose() { _http.Dispose(); }
    }

    /// <summary>DirectLine 活動（已將 Adaptive Card 轉成純文字）。</summary>
    public class BotActivity
    {
        public string Type { get; set; }
        public string Text { get; set; }
        /// <summary>卡片中可點選的項目（Action.Submit 字串 data），點選等同送出該文字。</summary>
        public List<string> Choices { get; } = new List<string>();
        /// <summary>suggestedActions（例如：很好 / 普通 / 很差）。</summary>
        public List<string> SuggestedActions { get; } = new List<string>();

        internal static BotActivity From(Dictionary<string, object> a)
        {
            var r = new BotActivity { Type = GaiAgentClient.Str(a, "type") };
            var sb = new StringBuilder(GaiAgentClient.Str(a, "text") ?? "");

            if (a.ContainsKey("attachments"))
            {
                foreach (Dictionary<string, object> att in GaiAgentClient.AsList(a["attachments"]))
                {
                    var lines = new List<string>();
                    Walk(att.ContainsKey("content") ? att["content"] : null, lines, r.Choices);
                    if (lines.Count > 0)
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(string.Join(Environment.NewLine, lines));
                    }
                }
            }
            if (a.ContainsKey("suggestedActions") && a["suggestedActions"] is Dictionary<string, object> sa
                && sa.ContainsKey("actions"))
            {
                foreach (Dictionary<string, object> act in GaiAgentClient.AsList(sa["actions"]))
                    r.SuggestedActions.Add(GaiAgentClient.Str(act, "value") ?? GaiAgentClient.Str(act, "title"));
            }
            // 去掉卡片中沒有文字的連結 [](url)
            r.Text = Regex.Replace(sb.ToString(), @"\[\]\([^)]*\)\s*", "").Trim();
            return r;
        }

        private static void Walk(object o, List<string> lines, List<string> choices)
        {
            if (o is Dictionary<string, object> d)
            {
                string type = GaiAgentClient.Str(d, "type");
                if ((type == "TextBlock" || type == "TextRun") && d.ContainsKey("text"))
                    lines.Add(GaiAgentClient.Str(d, "text"));
                if (type == "Action.Submit" && d.ContainsKey("data") && d["data"] is string s && !choices.Contains(s))
                    choices.Add(s);
                foreach (var kv in d)
                    if (kv.Key != "text") Walk(kv.Value, lines, choices);
            }
            else
            {
                foreach (var x in GaiAgentClient.AsList(o)) Walk(x, lines, choices);
            }
        }
    }
}
