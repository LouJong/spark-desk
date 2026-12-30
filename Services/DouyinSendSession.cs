using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SparkDesk.Services;

/// <summary>
/// Product-side A2 executor: one explicitly confirmed recipient, one exact
/// approved message, one trusted click. No retry around the send click exists.
/// </summary>
public sealed class DouyinSendSession : Window
{
    private const string TargetUrl = "https://www.douyin.com/chat?isPopup=1";
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private readonly string _targetName;
    private readonly string _message;
    private readonly WebView2 _view = new();
    private readonly List<CoreWebView2DevToolsProtocolEventReceiver> _receivers = new();
    private readonly TaskCompletionSource<SendAttemptResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<(int Status, byte[] Body)> _ack = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<string> _sendIds = new(StringComparer.Ordinal);
    private CoreWebView2? _core;
    private bool _clicked;
    private bool _editCleared;
    private bool _messageVisible;
    private int _requestStatus;
    private bool _finished;

    public Task<SendAttemptResult> Completion => _completion.Task;

    public DouyinSendSession(AppPaths paths, AppLog log, string targetName, string message)
    {
        _paths = paths;
        _log = log;
        _targetName = targetName;
        _message = message;
        Title = "火花助手 · 手动确认发送";
        Width = 1300;
        Height = 900;
        Left = -32000;
        Top = -32000;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = System.Windows.Media.Brushes.White;
        Content = _view;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _log.Info("manual-send-session-start");
            var env = await CoreWebView2Environment.CreateAsync(null, _paths.ProfileDirectory, new CoreWebView2EnvironmentOptions());
            if (_finished) return;
            await _view.EnsureCoreWebView2Async(env);
            if (_finished) return;
            var core = _view.CoreWebView2;
            _core = core;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.PermissionRequested += (_, a) => a.State = CoreWebView2PermissionState.Deny;
            foreach (var name in new[] { "Network.requestWillBeSent", "Network.responseReceived", "Network.loadingFinished" })
            {
                var receiver = core.GetDevToolsProtocolEventReceiver(name);
                receiver.DevToolsProtocolEventReceived += (_, a) => OnCdp(name, a.ParameterObjectAsJson);
                _receivers.Add(receiver);
            }
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            core.Navigate(TargetUrl);
            await RunAsync(core);
        }
        catch (Exception ex)
        {
            _log.Info($"manual-send-error type={ex.GetType().Name}");
            Complete(new SendAttemptResult { Uncertain = _clicked, Error = _clicked ? "发送后出现异常，结果不明，请人工核对。" : "打开官方会话失败，尚未发送。" });
            CloseQuietly();
        }
    }

    private void OnCdp(string name, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (name == "Network.requestWillBeSent")
            {
                var request = root.GetProperty("request");
                var url = request.GetProperty("url").GetString() ?? "";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
                var method = request.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
                if (method == "POST" && uri.Host == "imapi.douyin.com" && uri.AbsolutePath == "/v1/message/send")
                {
                    var id = root.GetProperty("requestId").GetString() ?? "";
                    lock (_sendIds) _sendIds.Add(id);
                    _log.Info("manual-send-request-seen");
                }
            }
            else if (name == "Network.responseReceived")
            {
                var id = root.GetProperty("requestId").GetString() ?? "";
                bool isSend;
                lock (_sendIds) isSend = _sendIds.Contains(id);
                if (isSend && root.TryGetProperty("response", out var resp))
                {
                    _requestStatus = resp.TryGetProperty("status", out var st) ? st.GetInt32() : 0;
                    _log.Info($"manual-send-response-seen status={_requestStatus}");
                }
            }
            else if (name == "Network.loadingFinished")
            {
                var id = root.GetProperty("requestId").GetString() ?? "";
                bool isSend;
                lock (_sendIds) isSend = _sendIds.Contains(id);
                if (isSend) _ = ReadAckAsync(id);
            }
        }
        catch (Exception ex)
        {
            _log.Info($"manual-send-cdp-error type={ex.GetType().Name}");
        }
    }

    private async Task ReadAckAsync(string id)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (_core is null) return;
                var raw = await _core.CallDevToolsProtocolMethodAsync("Network.getResponseBody", JsonSerializer.Serialize(new { requestId = id }));
                using var doc = JsonDocument.Parse(raw);
                var body = doc.RootElement.GetProperty("body").GetString() ?? "";
                var b64 = doc.RootElement.TryGetProperty("base64Encoded", out var b) && b.GetBoolean();
                var bytes = b64 ? Convert.FromBase64String(body) : Encoding.UTF8.GetBytes(body);
                _log.Info($"manual-send-ack-body bytes={bytes.Length}");
                _ack.TrySetResult((_requestStatus, bytes));
                return;
            }
            catch (Exception ex)
            {
                if (attempt < 7) await Task.Delay(220);
                _log.Info($"manual-send-ack-read-retry attempt={attempt + 1} type={ex.GetType().Name}");
            }
        }
        _log.Info("manual-send-ack-body-unavailable");
        _ack.TrySetResult((_requestStatus, Array.Empty<byte>()));
    }

    private async Task RunAsync(CoreWebView2 core)
    {
        var count = 0;
        for (var i = 0; i < 55 && count == 0; i++)
        {
            await Task.Delay(400);
            var raw = await core.ExecuteScriptAsync("document.querySelectorAll('[data-e2e=\"conversation-item\"]').length");
            int.TryParse(raw, out count);
        }
        if (count == 0) { Complete(new SendAttemptResult { Error = "消息页未加载出会话列表，尚未发送。" }); CloseQuietly(); return; }
        await Task.Delay(2500);
        var targetJson = JsonSerializer.Serialize(_targetName);
        var located = false;
        var matchesAtLocation = 0;
        var rect = new { x = 0.0, y = 0.0 };
        for (var pass = 0; pass < 2 && !located; pass++)
        {
            foreach (var frac in new[] { 0.0, 0.08, 0.16, 0.24, 0.32, 0.40, 0.48, 0.56, 0.64, 0.72, 0.80, 0.88, 0.96, 1.0 })
            {
                await core.ExecuteScriptAsync($$"""
                    (() => { const l=document.querySelector('.conversationConversationListwrapper'); if(!l)return; l.scrollTop=Math.round(Math.max(0,l.scrollHeight-l.clientHeight)*{{frac.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}}); l.dispatchEvent(new Event('scroll',{bubbles:true})); })()
                    """);
                await Task.Delay(520);
                var probe = await ExecuteAsync(core, $$"""
                    (() => {
                      const clean=s=>String(s||'').replace(/\u00a0/g,' ').replace(/\s+/g,' ').trim();
                      const target={{targetJson}};
                      const matches=Array.from(document.querySelectorAll('[data-e2e="conversation-item"]')).filter(r=>clean((r.querySelector('.conversationConversationItemtitle')||{}).textContent)==target);
                      if(!matches.length)return JSON.stringify({count:0});
                      matches[0].scrollIntoView({block:'center'});
                      const b=matches[0].getBoundingClientRect();
                      return JSON.stringify({count:matches.length,x:b.left+b.width/2,y:b.top+b.height/2});
                    })()
                    """);
                using var d = JsonDocument.Parse(probe);
                if (d.RootElement.TryGetProperty("count", out var cnt) && cnt.GetInt32() > 0)
                {
                    located = true;
                    matchesAtLocation = cnt.GetInt32();
                    await Task.Delay(350);
                    var again = await ExecuteAsync(core, $$"""
                        (() => { const clean=s=>String(s||'').replace(/\u00a0/g,' ').replace(/\s+/g,' ').trim(); const target={{targetJson}}; const m=Array.from(document.querySelectorAll('[data-e2e="conversation-item"]')).filter(r=>clean((r.querySelector('.conversationConversationItemtitle')||{}).textContent)==target); if(!m.length)return '{}'; const b=m[0].getBoundingClientRect(); return JSON.stringify({x:b.left+b.width/2,y:b.top+b.height/2,count:m.length}); })()
                        """);
                    using var a = JsonDocument.Parse(again);
                    if (a.RootElement.TryGetProperty("x", out var rx) && a.RootElement.TryGetProperty("y", out var ry))
                    {
                        rect = new { x = rx.GetDouble(), y = ry.GetDouble() };
                        matchesAtLocation = Math.Max(matchesAtLocation, a.RootElement.TryGetProperty("count", out var cc) ? cc.GetInt32() : 1);
                    }
                    break;
                }
            }
        }
        if (!located || matchesAtLocation != 1)
        {
            Complete(new SendAttemptResult { Error = located ? "目标昵称在列表中不唯一，已中止发送。" : "未找到已确认的目标好友，尚未发送。" });
            CloseQuietly();
            return;
        }
        await ClickAsync(core, rect.x, rect.y);
        await Task.Delay(3200);
        var before = await ReadComposerAsync(core);
        if (GetInt(before, "headerMatches") != 1 || GetString(before, "editorText").Length != 0)
        {
            Complete(new SendAttemptResult { Error = "无法确认当前会话是唯一目标或编辑器非空，已中止发送。" });
            CloseQuietly();
            return;
        }
        if (!TryRect(before, "editor", out var ex, out var ey))
        {
            Complete(new SendAttemptResult { Error = "未找到消息输入区，尚未发送。" });
            CloseQuietly();
            return;
        }
        await ClickAsync(core, ex, ey);
        await Task.Delay(350);
        await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = _message }));
        await Task.Delay(1200);
        var typed = await ReadComposerAsync(core);
        if (!string.Equals(GetString(typed, "editorText"), _message, StringComparison.Ordinal) || !TryRect(typed, "sendGlyph", out var sx, out var sy))
        {
            Complete(new SendAttemptResult { Error = "批准文案未能完整写入编辑器，已中止发送。" });
            CloseQuietly();
            return;
        }
        _log.Info("manual-send-click-dispatch");
        _clicked = true;
        await ClickAsync(core, sx, sy);
        var ackTask = await Task.WhenAny(_ack.Task, Task.Delay(9500));
        var ackOk = ackTask == _ack.Task;
        await Task.Delay(1700);
        var after = await ReadComposerAsync(core);
        _editCleared = GetString(after, "editorText").Length == 0;
        _messageVisible = GetBool(after, "messageVisible");
        if (!ackOk)
        {
            var uncertain = new SendAttemptResult
            {
                Uncertain = true, ClickDispatched = true, EditorCleared = _editCleared, MessageVisible = _messageVisible,
                HttpResponseStatus = _requestStatus, Error = "发送后未在时限内收到确认回执，结果不明，请人工检查，系统不会自动重发。"
            };
            Complete(uncertain); CloseQuietly(); return;
        }
        var ack = await _ack.Task;
        var parsed = ParseAck(ack.Body);
        // Some successful responses arrive in a compact protobuf variant whose
        // business JSON is absent. In that case HTTP 2xx plus the official UI
        // clearing the composer and showing the sent message is the available
        // delivery evidence. An explicitly parsed non-zero business code still
        // fails confirmation.
        var confirmed = ack.Status is >= 200 and < 300 && _editCleared && _messageVisible &&
                        parsed.StatusCode is 0 or -1;
        Complete(new SendAttemptResult
        {
            Confirmed = confirmed,
            Uncertain = !confirmed && ack.Status is >= 200 and < 300 && _clicked,
            ClickDispatched = true,
            EditorCleared = _editCleared,
            MessageVisible = _messageVisible,
            HttpResponseStatus = ack.Status,
            BusinessStatusCode = parsed.StatusCode,
            ServerMessageId = parsed.MessageId,
            Error = confirmed ? null : "发送回执未满足成功条件，请人工核对，系统不会自动重发。"
        });
        _log.Info($"manual-send-finished confirmed={confirmed} http={ack.Status} business={parsed.StatusCode} editorCleared={_editCleared}");
        CloseQuietly();
    }

    private async Task<string> ReadComposerAsync(CoreWebView2 core)
    {
        return await ExecuteAsync(core, $$"""
            (() => {
              const clean=s=>String(s||'').replace(/\u200b/g,'').replace(/\u00a0/g,' ').trim();
              const target={{JsonSerializer.Serialize(_targetName)}}, message={{JsonSerializer.Serialize(_message)}};
              const rect=el=>{if(!el)return null;const r=el.getBoundingClientRect();const cs=getComputedStyle(el);return{visible:r.width>0&&r.height>0&&cs.display!=='none'&&cs.visibility!=='hidden',x:Math.round(r.left),y:Math.round(r.top),w:Math.round(r.width),h:Math.round(r.height),cx:r.left+r.width/2,cy:r.top+r.height/2};};
              const editor=document.querySelector('[data-slate-editor="true"][contenteditable="true"]');
              const svg=document.querySelector('.e2e-send-msg-btn');
              const hdr=Array.from(document.querySelectorAll('*')).filter(el=>el.children.length===0&&rect(el)&&rect(el).visible&&rect(el).x>320&&clean(el.textContent)===target).length;
              const text=document.body?document.body.innerText:'';
              return JSON.stringify({headerMatches:hdr,editorText:clean(editor?editor.innerText||editor.textContent:''),editor:rect(editor),sendGlyph:rect(svg),messageVisible:text.includes(message)});
            })()
            """);
    }

    private static (int StatusCode, string? MessageId) ParseAck(byte[] body)
    {
        if (body.Length == 0) return (-1, null);
        var status = -1;
        string? id = null;
        try
        {
            var outer = Fields(body, 0, body.Length);
            foreach (var f in outer.Where(x => x.Number == 6 && x.Wire == 2))
            {
                foreach (var inner in Fields(f.Bytes!, 0, f.Bytes!.Length).Where(x => x.Wire == 2))
                {
                    var sub = Fields(inner.Bytes!, 0, inner.Bytes!.Length);
                    var uuid = sub.FirstOrDefault(x => x.Number == 4 && x.Wire == 2).Bytes;
                    if (uuid is { Length: 36 } && Guid.TryParse(Encoding.UTF8.GetString(uuid), out _)) id = Encoding.UTF8.GetString(uuid);
                    foreach (var s in sub.Where(x => x.Wire == 2).Select(x => x.Bytes))
                    {
                        if (s is null) continue;
                        var text = Encoding.UTF8.GetString(s);
                        if (!text.StartsWith("{")) continue;
                        using var doc = JsonDocument.Parse(text);
                        if (doc.RootElement.TryGetProperty("status_code", out var sc) && sc.TryGetInt32(out var code)) status = code;
                    }
                }
            }
        }
        catch { /* uncertain ack returns -1 */ }
        return (status, id);
    }

    private readonly record struct PField(int Number, int Wire, byte[]? Bytes);
    private static List<PField> Fields(byte[] data, int offset, int length)
    {
        var list = new List<PField>(); var p = offset; var end = offset + length;
        while (p < end)
        {
            var tag = ReadVarint(data, ref p, end); var number = (int)(tag >> 3); var wire = (int)(tag & 7);
            if (wire == 0) { ReadVarint(data, ref p, end); list.Add(new PField(number, wire, null)); }
            else if (wire == 1) { p += 8; list.Add(new PField(number, wire, null)); }
            else if (wire == 2) { var n = (int)ReadVarint(data, ref p, end); if (n < 0 || p + n > end) throw new InvalidDataException(); list.Add(new PField(number, wire, data[p..(p + n)])); p += n; }
            else if (wire == 5) { p += 4; list.Add(new PField(number, wire, null)); }
            else throw new InvalidDataException();
        }
        return list;
    }
    private static ulong ReadVarint(byte[] data, ref int p, int end)
    {
        ulong v = 0; var s = 0;
        while (p < end && s <= 63) { var b = data[p++]; v |= (ulong)(b & 0x7f) << s; if ((b & 0x80) == 0) return v; s += 7; }
        throw new InvalidDataException();
    }

    private static async Task ClickAsync(CoreWebView2 core, double x, double y)
    {
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 }));
    }
    private static async Task<string> ExecuteAsync(CoreWebView2 core, string script)
    {
        var raw = await core.ExecuteScriptAsync(script);
        if (raw is "null" or "undefined") return "{}";
        try { return JsonSerializer.Deserialize<string>(raw) ?? "{}"; } catch { return "{}"; }
    }
    private static string GetString(string json, string name) { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty(name, out var v) ? v.GetString() ?? "" : ""; }
    private static bool GetBool(string json, string name) { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True; }
    private static int GetInt(string json, string name) { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0; }
    private static bool TryRect(string json, string name, out double x, out double y)
    {
        x = y = 0; using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty(name, out var o) || o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("visible", out var vis) || !vis.GetBoolean()) return false;
        x = o.GetProperty("cx").GetDouble(); y = o.GetProperty("cy").GetDouble(); return true;
    }

    private void Complete(SendAttemptResult result) { _finished = true; _completion.TrySetResult(result); }
    private void CloseQuietly() => Dispatcher.BeginInvoke(new Action(() => { try { Close(); } catch { } }));
    private void OnClosed(object? sender, EventArgs e)
    {
        _finished = true;
        if (!_completion.Task.IsCompleted)
            _completion.TrySetResult(new SendAttemptResult { Uncertain = _clicked, Cancelled = !_clicked, Error = _clicked ? "发送窗口意外关闭，结果不明。" : "发送窗口已关闭，尚未发送。" });
        try { _view.Dispose(); } catch { }
    }
}
