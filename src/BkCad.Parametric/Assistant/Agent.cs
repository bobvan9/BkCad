// Ported from reference/everything/src/parametric/src/assistant/agent.ts (AGPL-3.0-only).
// The conversation loop: send the user's message with a snapshot of the part,
// stream the reply, run the tools it calls, send their results back, and
// repeat until the model answers without calling tools. Nothing here touches
// the page: the chat function, the tools and the snapshot come from the
// caller, so a whole exchange can be played out in a test with a scripted
// model.
//
// The transcript is in the shape Puter's AI takes (OpenAI's). Every tool call
// gets an answer, even one that was stopped, or the next request would be
// refused as malformed. Screenshots go in a user message after the tool
// results and only with the round that took them.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Model;
using BkCad.Parametric.Platform;

namespace BkCad.Parametric.Assistant;

public sealed class Step
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public JsonObject Args { get; set; } = new();
    /// <summary>running | done | error | skipped</summary>
    public string Status { get; set; } = "running";
    /// <summary>First line of the result (or the error).</summary>
    public string? Summary { get; set; }
    public bool? Changed { get; set; }
    public string? Image { get; set; }

    public Step Clone() => new()
    {
        Id = Id, Name = Name, Args = Args, Status = Status, Summary = Summary, Changed = Changed, Image = Image,
    };
}

public sealed class AgentEvent
{
    /// <summary>text | step | writing | round | retry | filesRefused</summary>
    public string Type { get; set; } = "";
    public string? Text { get; set; }
    public Step? Step { get; set; }
    /// <summary>The model has begun writing a call to this tool.</summary>
    public string? Name { get; set; }
    /// <summary>A request failed in a way that may pass: it is sent again after a wait.</summary>
    public int? Attempt { get; set; }
    public Exception? Error { get; set; }
    /// <summary>The AI service refused these files; the reply goes on without them.</summary>
    public List<string>? Names { get; set; }
}

public sealed class ExchangeResult
{
    public bool Stopped { get; set; }
    public Exception? Error { get; set; }
    public bool Cut { get; set; }
    public List<Step> Steps { get; set; } = new();
}

public sealed class AgentOptions
{
    public ChatFn Chat { get; set; } = Ai.PuterChat;
    public Func<List<ToolSpec>> Tools { get; set; } = () => new();
    public Func<string, JsonObject, Task<ToolResult>> RunTool { get; set; } = (_, _) => Task.FromResult(new ToolResult());
    public string System { get; set; } = "";
    public Func<string> Snapshot { get; set; } = () => "";
    /// <summary>
    /// Resolves once the part is built as it is (a change just made or a part just
    /// opened may still be rebuilding): a message's snapshot is taken then.
    /// </summary>
    public Func<Task>? Ready { get; set; }
    public Func<string> Model { get; set; } = () => "";
    /// <summary>Whether a tool changes the part: after one fails, the reply's later ones are not run.</summary>
    public Func<string, bool>? Changes { get; set; }
    /// <summary>Milliseconds to wait before retry n (tests).</summary>
    public Func<int, double>? RetryDelay { get; set; }
}

public static class Agent
{
    public const int MAX_OUTPUT_TOKENS = 16000;
    /// <summary>A tool result from an earlier message is cut to this much in later requests.</summary>
    private const int OLD_RESULT_CHARS = 1500;
    /// <summary>
    /// One tool result is cut to this much (about 20k tokens): a sketch of an
    /// imported drawing or get_model on every feature can run to megabytes, and a
    /// request that outgrows the model's context fails, again on every retry.
    /// </summary>
    internal const int MAX_RESULT_CHARS = 80000;
    /// <summary>Roughly how much transcript is sent at most (characters).</summary>
    public const int HISTORY_BUDGET = 300000;
    /// <summary>A request that fails before anything arrived because the service was busy or the connection dropped is sent again this many times.</summary>
    public const int MAX_RETRIES = 3;
    /// <summary>Wait before retry n (1, 2, 4 s, give or take 15%).</summary>
    internal static double Backoff(int n) => 1000 * Math.Pow(2, n - 1) * (0.85 + Random.Shared.NextDouble() * 0.3);
    private const string STATE_OPEN = "<part_state>";
    private const string STATE_CLOSE = "</part_state>";
    private const string NO_IMAGE = "[A screenshot was shown here earlier.]";
    private const string NO_TEXT = "(The user sent the files below without a message.)";
    private const char LT_QUOTE = (char)0x2039;
    internal const char ELL = (char)0x2026;

    internal static readonly JsonSerializerOptions JsonWriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>JSON.stringify: compact, non-ASCII kept as it is.</summary>
    internal static string JsonText(JsonNode? node) => node?.ToJsonString(JsonWriteOptions) ?? "null";

    /// <summary>The user's words without the snapshot sent with them.</summary>
    public static string UserText(JsonNode? content)
    {
        string s;
        if (content is JsonValue jv && JsonUtil.Str(jv) is { } sv) s = sv;
        else if (content is JsonArray arr)
        {
            s = "";
            foreach (var p in arr)
                if (p is JsonObject po && JsonUtil.Str(po["type"]) == "text") { s = JsonUtil.Str(po["text"]) ?? ""; break; }
        }
        else s = "";
        var end = s.IndexOf(STATE_CLOSE, StringComparison.Ordinal);
        return s.StartsWith(STATE_OPEN, StringComparison.Ordinal) && end >= 0 ? s[(end + STATE_CLOSE.Length)..].Trim() : s;
    }

    private static string Cut(string s, int n) => s.Length > n ? s[..n] + "\n[" + ELL + "cut from an earlier turn; call the tool again if needed]" : s;

    private static bool IsUser(JsonObject m) => JsonUtil.Str(m["role"]) == "user";
    /// <summary>A message the user wrote (not the screenshots a tool took).</summary>
    private static bool IsTurn(JsonObject m) => IsUser(m) && !JsonUtil.Truthy(m["screenshot"]);
    private static bool IsScreenshot(JsonObject m) => IsUser(m) && JsonUtil.Truthy(m["screenshot"]);
    private static bool IsFilesRefused(JsonObject m) => JsonUtil.Truthy(m["filesRefused"]);

    private static List<AttachmentMeta> AttachmentsOf(JsonObject m)
    {
        var list = new List<AttachmentMeta>();
        if (m["attachments"] is JsonArray arr)
            foreach (var a in arr) list.Add(AttachmentMeta.FromJson(a));
        return list;
    }

    /// <summary>What the user wrote, with any files attached, as a message's content.</summary>
    public static JsonNode UserContent(string text, string snapshot, IReadOnlyList<Attachment>? attachments = null)
    {
        attachments ??= Array.Empty<Attachment>();
        var head = snapshot.Length > 0
            ? $"{STATE_OPEN}\n{Regex.Replace(snapshot, @"<(\s*/?\s*part_state)\b", LT_QUOTE + "$1", RegexOptions.IgnoreCase)}\n{STATE_CLOSE}\n\n{text}"
            : text;
        if (attachments.Count == 0) return JsonValue.Create(head)!;
        var parts = new JsonArray
        {
            new JsonObject { ["type"] = "text", ["text"] = head.Length > 0 ? head : NO_TEXT },
            new JsonObject { ["type"] = "text", ["text"] = Attach.AttachmentsIntro(attachments) },
        };
        foreach (var a in attachments)
            foreach (var b in a.Blocks)
                parts.Add(b.DeepClone());
        return parts;
    }

    private static int TextLen(JsonNode? content)
    {
        if (content is JsonValue jv && JsonUtil.Str(jv) is { } s) return s.Length;
        return -1;
    }

    private static int FirstTextLen(JsonArray arr)
    {
        if (arr.Count > 0 && arr[0] is JsonObject first && JsonUtil.Str(first["text"]) is { } t) return t.Length;
        return 0;
    }

    private static int SizeOf(JsonObject m, int i, Dictionary<int, int> weights)
    {
        int len;
        var c = m["content"];
        var sl = TextLen(c);
        if (sl >= 0) len = sl;
        else if (c is JsonArray arr) len = FirstTextLen(arr) + (weights.TryGetValue(i, out var w) ? w : 0);
        else len = 0;
        if (m.ContainsKey("tool_calls"))
        {
            var tc = m["tool_calls"];
            len += tc is null ? 2 : JsonText(tc).Length;
        }
        return len;
    }

    private static JsonObject WithContent(JsonObject m, string content)
    {
        var copy = new JsonObject();
        foreach (var kv in m)
            copy[kv.Key] = kv.Key == "content" ? JsonValue.Create(content) : kv.Value?.DeepClone();
        return copy;
    }

    /// <summary>
    /// The transcript as sent: instructions first; earlier messages' snapshots,
    /// long tool results and screenshots left out; files only with the latest few
    /// messages that fit in one request (older ones are named instead); the oldest
    /// turns dropped whole past the budget. Files do not count against it: they
    /// have their own limits (attachmentsFit), and a long PDF would otherwise push
    /// every earlier turn out of its request and the next ones. The latest turn is
    /// sent as it is, unless it alone outgrows the budget (a long build has no limit on rounds):
    /// then its earlier tool results are cut, oldest first, and the newest round's
    /// results, which the model is about to answer, stay whole.
    /// noShots leaves out the current screenshot too (a route that refuses images);
    /// noFilesAt names the files of the message at that index instead of sending them.
    /// </summary>
    public static List<JsonObject> RequestMessages(List<JsonObject> transcript, string system, int budget = HISTORY_BUDGET, bool noShots = false, int noFilesAt = -1)
    {
        int lastUser = -1;
        for (int i = transcript.Count - 1; i >= 0; i--) if (IsTurn(transcript[i])) { lastUser = i; break; }
        // Screenshots go only with the round that took them: the newest image message of the current turn.
        int lastImage = -1;
        for (int i = transcript.Count - 1; i > lastUser; i--) { var m = transcript[i]; if (IsScreenshot(m)) { lastImage = i; break; } }
        // Messages whose files are still sent: the latest few, newest first, while their files fit in one request together.
        var recent = new HashSet<int>();
        var carried = new List<AttachmentMeta>();
        var allTurns = new List<int>();
        for (int i = 0; i < transcript.Count; i++) if (IsTurn(transcript[i])) allTurns.Add(i);
        var turns = allTurns.Skip(Math.Max(0, allTurns.Count - Attach.ATTACHMENT_TURNS)).ToList();
        turns.Reverse();
        foreach (var i in turns)
        {
            var m = transcript[i];
            var atts = AttachmentsOf(m);
            if (atts.Count == 0 || m["content"] is not JsonArray || IsFilesRefused(m) || i == noFilesAt) { recent.Add(i); continue; }
            carried.AddRange(atts);
            if (i != lastUser && !Attach.AttachmentsFit(carried)) break;
            recent.Add(i);
        }
        var weights = new Dictionary<int, int>();
        var outList = new List<JsonObject>(transcript.Count);
        for (int i = 0; i < transcript.Count; i++)
        {
            var m = transcript[i];
            if (IsUser(m))
            {
                if (IsScreenshot(m))
                {
                    if (i != lastImage) { outList.Add(new JsonObject { ["role"] = "user", ["content"] = NO_IMAGE }); continue; }
                    if (noShots) { outList.Add(new JsonObject { ["role"] = "user", ["content"] = "[A screenshot was taken but could not be sent to you; rely on the text results.]" }); continue; }
                    weights[i] = 6400;
                    outList.Add(new JsonObject { ["role"] = "user", ["content"] = m["content"]?.DeepClone() });
                    continue;
                }
                var text = UserText(m["content"]);
                var atts = AttachmentsOf(m);
                if (atts.Count > 0)
                {
                    var refused = IsFilesRefused(m) || i == noFilesAt;
                    if (m["content"] is JsonArray arr && !refused && (i >= lastUser || recent.Contains(i)))
                    {
                        if (i >= lastUser)
                        {
                            outList.Add(new JsonObject { ["role"] = "user", ["content"] = arr.DeepClone() });
                            continue;
                        }
                        var contentArr = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text.Length > 0 ? text : NO_TEXT } };
                        for (int k = 1; k < arr.Count; k++) contentArr.Add(arr[k]?.DeepClone());
                        outList.Add(new JsonObject { ["role"] = "user", ["content"] = contentArr });
                        continue;
                    }
                    var gone = refused ? Attach.AttachmentsRefused(atts) : Attach.AttachmentsGone(atts);
                    // The current message keeps its snapshot.
                    var words = text;
                    if (i >= lastUser && m["content"] is JsonArray cur && cur.Count > 0 && cur[0] is JsonObject first)
                        words = JsonUtil.Str(first["text"]) ?? "";
                    outList.Add(new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = words.Length > 0 && words != NO_TEXT ? words + "\n\n" + gone : gone,
                    });
                    continue;
                }
                outList.Add(new JsonObject { ["role"] = "user", ["content"] = i >= lastUser ? m["content"]?.DeepClone() : text });
                continue;
            }
            if (i >= lastUser) { outList.Add(m); continue; }
            if (JsonUtil.Str(m["role"]) == "tool" && JsonUtil.Str(m["content"]) is { } tc && tc.Length > OLD_RESULT_CHARS)
            {
                outList.Add(WithContent(m, Cut(tc, OLD_RESULT_CHARS)));
                continue;
            }
            outList.Add(m);
        }
        double total = 0;
        for (int i = 0; i < outList.Count; i++) total += SizeOf(outList[i], i, weights);
        int start = 0;
        // Old turns go in steps of a quarter of the budget, not one at a time as the
        // conversation grows: where it starts then stays put for several requests,
        // which read it from the prompt cache instead of paying to write it all again.
        double step = budget / 4.0;
        double excess = total > budget ? Math.Ceiling((total - budget) / step) * step : 0;
        double dropped = 0;
        while (dropped < excess)
        {
            int next = -1;
            for (int i = start + 1; i < outList.Count; i++) if (IsTurn(transcript[i])) { next = i; break; }
            if (next < 0 || next > lastUser) break;
            for (int i = start; i < next; i++) dropped += SizeOf(outList[i], i, weights);
            start = next;
        }
        total -= dropped;
        int newest = outList.Count;
        while (newest > lastUser + 1 && (JsonUtil.Str(outList[newest - 1]["role"]) == "tool" || IsUser(transcript[newest - 1]))) newest--;
        for (int i = lastUser + 1; i < newest && total > budget; i++)
        {
            var m = outList[i];
            if (JsonUtil.Str(m["role"]) != "tool" || JsonUtil.Str(m["content"]) is not { } mc || mc.Length <= OLD_RESULT_CHARS) continue;
            var shorter = WithContent(m, mc[..OLD_RESULT_CHARS] + "\n[" + ELL + "cut to keep the conversation within the model's limit; call the tool again if needed]");
            total -= SizeOf(m, i, weights) - SizeOf(shorter, i, weights);
            outList[i] = shorter;
        }
        var result = new List<JsonObject> { new() { ["role"] = "system", ["content"] = system } };
        for (int i = start; i < outList.Count; i++) result.Add(outList[i]);
        return result;
    }

    private static readonly HashSet<string> ACCOUNT_CODES = new()
    {
        "upstream_credits_exhausted", "upstream_auth_failed", "permission_denied", "insufficient_funds", "auth_canceled", "auth_required", "puter_unavailable",
    };

    /// <summary>Whether a failure is about the account (credits, sign-in), not about what was sent.</summary>
    internal static bool AboutAccount(Exception e)
    {
        var code = e switch
        {
            AiException ai => ai.Code,
            PuterError pe => pe.Code,
            _ => null,
        } ?? "";
        if (ACCOUNT_CODES.Contains(code)) return true;
        return Regex.IsMatch(e.Message ?? "", "insufficient|credit|funds|balance|sign in|log in|unauthori[sz]ed", RegexOptions.IgnoreCase);
    }

    /// <summary>The newest message whose files are still sent, or -1.</summary>
    internal static int NewestFiles(List<JsonObject> messages)
    {
        var turns = 0;
        for (int i = messages.Count - 1; i >= 0 && turns < Attach.ATTACHMENT_TURNS; i--)
        {
            var m = messages[i];
            if (!IsTurn(m)) continue;
            turns++;
            if (m["attachments"] is JsonArray atts && atts.Count > 0 && !IsFilesRefused(m) && m["content"] is JsonArray content && content.Count > 1) return i;
        }
        return -1;
    }

    /// <summary>Drops the image data of screenshots already taken (requests show them as NO_IMAGE).</summary>
    internal static void ReleaseShots(List<JsonObject> messages)
    {
        foreach (var m in messages)
            if (IsScreenshot(m) && !(m["content"] is JsonValue cv && JsonUtil.Str(cv) == NO_IMAGE))
                m["content"] = NO_IMAGE;
    }
}

public sealed class AgentSession
{
    private sealed class Call
    {
        public string Id = "";
        public string Name = "";
        public JsonObject Input = new();
    }

    private sealed class RunState
    {
        public bool Stopped;
        private readonly TaskCompletionSource<bool> stopTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> StopSignal => stopTcs.Task;
        public void Stop()
        {
            if (!Stopped) { Stopped = true; stopTcs.TrySetResult(true); }
        }
    }

    private readonly AgentOptions o;
    private List<JsonObject> transcript = new();
    private RunState? running;

    internal AgentSession(AgentOptions options) => o = options;

    public bool Busy => running is not null;
    public List<JsonObject> Messages => transcript;

    /// <summary>Sends what the user wrote, with the part's snapshot as it is now and any files they attached.</summary>
    public Task<ExchangeResult> SendAsync(string text, Action<AgentEvent>? onEvent = null, IReadOnlyList<Attachment>? attachments = null)
    {
        if (running is not null) throw new InvalidOperationException("The assistant is still answering");
        return ExchangeAsync(onEvent, messages =>
        {
            // A turn that failed before the model answered is closed first, so roles keep alternating.
            if (messages.Count > 0 && JsonUtil.Str(messages[^1]["role"]) != "assistant")
                messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = "(My previous reply did not finish.)" });
            var list = attachments ?? Array.Empty<Attachment>();
            var content = Agent.UserContent(text, o.Snapshot(), list);
            if (list.Count > 0)
            {
                var metas = new JsonArray();
                foreach (var a in list) metas.Add(Attach.MetaOf(a).ToJson());
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = content, ["attachments"] = metas });
            }
            else messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });
            // A screenshot goes only with the round that took it.
            Agent.ReleaseShots(messages);
            // Files older than the turns they go with are never sent again, only named: their data is let go.
            var turns = new List<JsonObject>();
            foreach (var m in messages) if (IsTurn(m)) turns.Add(m);
            for (int i = 0; i < turns.Count - Attach.ATTACHMENT_TURNS; i++)
            {
                var m = turns[i];
                if (m["attachments"] is JsonArray && m["content"] is JsonArray arr && arr.Count > 1)
                    m["content"] = new JsonArray(arr[0]?.DeepClone());
            }
        });
    }

    /// <summary>Ask again after a reply that failed: the transcript is where the failure left it.</summary>
    public Task<ExchangeResult> RetryAsync(Action<AgentEvent>? onEvent = null)
    {
        if (running is not null) throw new InvalidOperationException("The assistant is still answering");
        return ExchangeAsync(onEvent, null);
    }

    public void Stop() => running?.Stop();

    /// <summary>Starts over; an exchange still running ends at once, or when the step it is running finishes.</summary>
    public void Reset()
    {
        running?.Stop();
        transcript = new List<JsonObject>();
    }

    private static bool IsUser(JsonObject m) => JsonUtil.Str(m["role"]) == "user";
    private static bool IsTurn(JsonObject m) => IsUser(m) && !JsonUtil.Truthy(m["screenshot"]);
    private static bool IsScreenshot(JsonObject m) => IsUser(m) && JsonUtil.Truthy(m["screenshot"]);

    private static async Task RunReady(Func<Task> ready)
    {
        try { await ready(); } catch { /* the snapshot is taken as the part is */ }
    }

    private static async Task DisposeQuietly(IAsyncEnumerator<StreamPart> iter)
    {
        try { await iter.DisposeAsync(); } catch { }
    }

    private async Task<ExchangeResult> ExchangeAsync(Action<AgentEvent>? onEvent, Action<List<JsonObject>>? start)
    {
        var messages = transcript;
        void Emit(AgentEvent e)
        {
            try { onEvent?.Invoke(e); } catch { /* a failing handler does not stop the exchange */ }
        }
        var run = new RunState();
        running = run;
        var steps = new List<Step>();
        var imagesRefused = false;
        /// <summary>The message whose files were left out of a request that then went through (-1: none tried).</summary>
        var noFilesAt = -1;
        try
        {
            if (start is not null)
            {
                // Stop does not wait for the rebuild; the message joins the conversation either way.
                if (o.Ready is not null) await Task.WhenAny(RunReady(o.Ready), run.StopSignal);
                start(messages);
                if (run.Stopped) return new ExchangeResult { Stopped = true, Steps = steps };
            }
            // No limit on rounds: the model works until it answers, or the user presses Stop.
            for (int round = 0; ; round++)
            {
                if (round != 0) Emit(new AgentEvent { Type = "round" });
                var textBuf = new StringBuilder();
                var wasCut = false;
                /// <summary>The reply's last part was a tool call: a cut there fell inside that call's arguments.</summary>
                var endedInCall = false;
                var calls = new List<Call>();
                var req = Agent.RequestMessages(messages, o.System, Agent.HISTORY_BUDGET, imagesRefused, noFilesAt);
                var retries = 0;
                for (;;)
                {
                    try
                    {
                        // Stop aborts the request: return() alone waits for the part the stream is waiting on.
                        using var abort = new CancellationTokenSource();
                        var iter = o.Chat(req, new ChatOptions
                        {
                            Model = o.Model(),
                            Tools = o.Tools().Select(t => t.ToJson()).ToList(),
                            MaxTokens = Agent.MAX_OUTPUT_TOKENS,
                            Signal = abort.Token,
                        }).GetAsyncEnumerator(abort.Token);
                        var abandoned = false;
                        try
                        {
                            for (;;)
                            {
                                var moveTask = iter.MoveNextAsync().AsTask();
                                var finished = await Task.WhenAny(moveTask, run.StopSignal);
                                if (finished != moveTask)
                                {
                                    abort.Cancel();
                                    // The stream is left to end on its own: its Dispose may wait for the part it is waiting on.
                                    _ = DisposeQuietly(iter);
                                    abandoned = true;
                                    break;
                                }
                                if (!await moveTask) break;
                                var part = iter.Current;
                                if (part.Type == "text")
                                {
                                    var pt = part.Text ?? "";
                                    textBuf.Append(pt);
                                    endedInCall = false;
                                    Emit(new AgentEvent { Type = "text", Text = pt });
                                }
                                else if (part.Type == "tool")
                                {
                                    calls.Add(new Call
                                    {
                                        Id = string.IsNullOrEmpty(part.Id) ? Ai.NewCallId() : part.Id,
                                        Name = part.Name ?? "",
                                        Input = part.Input ?? new JsonObject(),
                                    });
                                    endedInCall = true;
                                }
                                else if (part.Type == "toolStart") Emit(new AgentEvent { Type = "writing", Name = part.Name ?? "" });
                                else if (part.Type == "cut") wasCut = true;
                            }
                        }
                        finally
                        {
                            if (!abandoned) await DisposeQuietly(iter);
                        }
                        break;
                    }
                    catch (Exception e)
                    {
                        if (run.Stopped) break;
                        // What arrived before the failure is already on screen: such a reply is not sent again here.
                        if (textBuf.Length > 0 || calls.Count > 0) throw;
                        // The service was busy or the connection dropped: the same request, after a wait Stop cuts short.
                        if (retries < Agent.MAX_RETRIES && Ai.IsTransientError(e))
                        {
                            retries++;
                            Emit(new AgentEvent { Type = "retry", Attempt = retries, Error = e });
                            var delay = (o.RetryDelay ?? Agent.Backoff)(retries);
                            var wait = Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, delay)));
                            var waited = await Task.WhenAny(wait, run.StopSignal);
                            if (waited != wait) break;
                            continue;
                        }
                        // A request with a screenshot that fails before anything arrived: try once more without images.
                        int lastNonShot = -1;
                        for (int i = messages.Count - 1; i >= 0; i--)
                        {
                            var m = messages[i];
                            if (IsUser(m) && !JsonUtil.Truthy(m["screenshot"])) { lastNonShot = i; break; }
                        }
                        var hasShot = false;
                        for (int i = lastNonShot + 1; i < messages.Count; i++)
                            if (IsScreenshot(messages[i])) { hasShot = true; break; }
                        if (hasShot && !imagesRefused)
                        {
                            imagesRefused = true;
                            req = Agent.RequestMessages(messages, o.System, Agent.HISTORY_BUDGET, true, noFilesAt);
                            continue;
                        }
                        // A file the service cannot read (a PDF it cannot open, say) fails every request it goes
                        // with, the next messages' too: once more without the newest files, unless the account is why.
                        var files = noFilesAt < 0 && !Ai.IsTransientError(e) && !Agent.AboutAccount(e) ? Agent.NewestFiles(messages) : -1;
                        if (files >= 0)
                        {
                            noFilesAt = files;
                            req = Agent.RequestMessages(messages, o.System, Agent.HISTORY_BUDGET, imagesRefused, noFilesAt);
                            continue;
                        }
                        throw;
                    }
                }
                // That went through: those files are not sent again, and the user is told.
                if (noFilesAt >= 0 && !run.Stopped)
                {
                    var fm = messages[noFilesAt];
                    if (!JsonUtil.Truthy(fm["filesRefused"]))
                    {
                        fm["filesRefused"] = true;
                        if (fm["content"] is JsonArray farr) fm["content"] = new JsonArray(farr[0]?.DeepClone());
                        var names = new List<string>();
                        if (fm["attachments"] is JsonArray fatts)
                            foreach (var a in fatts)
                                names.Add(a is JsonObject ao ? JsonUtil.Str(ao["name"]) ?? "" : "");
                        Emit(new AgentEvent { Type = "filesRefused", Names = names });
                    }
                }
                if (run.Stopped)
                {
                    var stoppedText = textBuf.ToString();
                    if (stoppedText.Trim().Length > 0) messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = stoppedText });
                    return new ExchangeResult { Stopped = true, Steps = steps };
                }
                var text = textBuf.ToString();
                var empty = text.Trim().Length == 0 && calls.Count == 0;
                if (empty) text = "I have nothing to add.";
                if (wasCut && calls.Count == 0) text = text.TrimEnd() + "\n\n[My reply was cut off: it reached the length limit.]";
                // Puter hands over a call whose JSON the limit cut off as {} (not as unreadable text),
                // so the call is judged by where the reply stopped: running it would act on no arguments.
                var last = calls.Count > 0 ? calls[^1] : null;
                var lastCut = wasCut && last is not null && (endedInCall || last.Input["__unreadable"] is not null);
                var assistantMsg = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = text.Trim().Length > 0 ? text : null,
                };
                if (calls.Count > 0)
                {
                    var tcs = new JsonArray();
                    foreach (var c in calls)
                    {
                        tcs.Add(new JsonObject
                        {
                            ["id"] = c.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = c.Name,
                                ["arguments"] = Agent.JsonText(c.Input),
                            },
                        });
                    }
                    assistantMsg["tool_calls"] = tcs;
                }
                messages.Add(assistantMsg);
                if (calls.Count == 0)
                {
                    if (empty) Emit(new AgentEvent { Type = "text", Text = text });
                    return new ExchangeResult { Stopped = false, Cut = wasCut, Steps = steps };
                }
                var images = new List<string>();
                /// <summary>A change in this reply that failed: the later ones were written expecting it to work.</summary>
                string? failed = null;
                foreach (var call in calls)
                {
                    var step = new Step { Id = call.Id, Name = call.Name, Args = call.Input, Status = "running" };
                    steps.Add(step);
                    var changes = o.Changes?.Invoke(call.Name) ?? false;
                    string content;
                    if (run.Stopped)
                    {
                        step.Status = "skipped";
                        content = "Not run: the user stopped the assistant.";
                    }
                    else if (failed != null && changes)
                    {
                        step.Status = "skipped";
                        step.Summary = "Not run: an earlier change in this reply failed.";
                        content = $"Not run: {failed} earlier in this reply failed, and this change may depend on it. The part is as that error left it; call this again if it still applies.";
                    }
                    else if (lastCut && ReferenceEquals(call, last))
                    {
                        step.Status = "error";
                        step.Summary = "The reply hit its length limit while writing this step.";
                        content = "Error: not run. Your reply reached the output limit while writing this call, so its arguments were cut off. Split the work into smaller calls.";
                    }
                    else if (call.Input["__unreadable"] is not null)
                    {
                        step.Status = "error";
                        step.Summary = "The arguments could not be read.";
                        content = "Error: the arguments could not be read as JSON.";
                    }
                    else
                    {
                        Emit(new AgentEvent { Type = "step", Step = step.Clone() });
                        // A tool cannot be interrupted: a Stop while it runs waits for it, so
                        // its change lands inside this exchange (one undo step) and is reported.
                        ToolResult result;
                        try { result = await o.RunTool(call.Name, call.Input); }
                        catch (Exception e) { result = new ToolResult { Ok = false, Content = "Error: " + e.Message }; }
                        step.Status = result.Ok ? "done" : "error";
                        step.Changed = result.Changed == true;
                        var firstLine = Regex.Replace(result.Content, @"\AError:\s*", "").Split('\n')[0];
                        step.Summary = firstLine[..Math.Min(300, firstLine.Length)];
                        if (!string.IsNullOrEmpty(result.Image)) { step.Image = result.Image; images.Add(result.Image); }
                        content = result.Content.Length > Agent.MAX_RESULT_CHARS
                            ? result.Content[..Agent.MAX_RESULT_CHARS] + "\n[" + Agent.ELL + $"cut: the result had {Units.Locale(result.Content.Length)} characters. Ask for less at a time (fewer features, a filter or a limit).]"
                            : result.Content;
                    }
                    if (changes && step.Status == "error" && failed is null) failed = call.Name;
                    Emit(new AgentEvent { Type = "step", Step = step.Clone() });
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = content });
                }
                if (images.Count > 0)
                {
                    var parts = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = images.Count == 1 ? "The screenshot from capture_view:" : $"The {images.Count} screenshots from capture_view, in order:",
                        },
                    };
                    foreach (var url in images)
                    {
                        var m = Regex.Match(url, @"\Adata:([^;,]+);base64,(.*)\z");
                        if (!m.Success) continue;
                        parts.Add(new JsonObject
                        {
                            ["type"] = "image",
                            ["source"] = new JsonObject
                            {
                                ["type"] = "base64",
                                ["media_type"] = m.Groups[1].Value,
                                ["data"] = m.Groups[2].Value,
                            },
                        });
                    }
                    // Only the newest screenshot is ever sent again: let the older ones' data go.
                    Agent.ReleaseShots(messages);
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = parts, ["screenshot"] = true });
                }
                if (run.Stopped) return new ExchangeResult { Stopped = true, Steps = steps };
            }
        }
        catch (Exception error)
        {
            return new ExchangeResult { Stopped = run.Stopped, Error = error, Steps = steps };
        }
        finally
        {
            if (ReferenceEquals(running, run)) running = null;
        }
    }
}

public static class AgentFactory
{
    public static AgentSession CreateAgent(AgentOptions o) => new(o);
}
