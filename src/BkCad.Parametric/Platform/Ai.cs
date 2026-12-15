// Ported from reference/everything/src/parametric/src/platform/ai.ts (AGPL-3.0-only).
// Puter AI chat with tool calling, streamed. Messages are in the OpenAI shape
// Puter takes (system, user, assistant with tool_calls, tool); replies come
// back as text pieces and tool calls as they arrive.

using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Platform;

/// <summary>An Error for whatever the SDK threw (it often throws a plain { error: { message } } object).</summary>
public sealed class AiException : Exception
{
    public string? Code { get; set; }
    /// <summary>Error name (DOMException names such as AbortError).</summary>
    public string? Name { get; set; }
    public AiException(string? message = null) : base(message ?? "") { }
}

public sealed class ChatOptions
{
    public string? Model { get; set; }
    public List<JsonObject>? Tools { get; set; }
    public int? MaxTokens { get; set; }
    /// <summary>Aborting it ends the request and its stream (Stop).</summary>
    public CancellationToken Signal { get; set; } = CancellationToken.None;
}

public delegate IAsyncEnumerable<StreamPart> ChatFn(List<JsonObject> messages, ChatOptions opts);

public sealed class StreamPart
{
    public string Type { get; set; } = "";
    public string? Text { get; set; }
    public string? Id { get; set; }
    public string? Name { get; set; }
    public JsonObject? Input { get; set; }

    public static StreamPart TextPart(string text) => new() { Type = "text", Text = text };
    public static StreamPart Tool(string id, string name, JsonObject input) => new() { Type = "tool", Id = id, Name = name, Input = input };
    /// <summary>The model has begun writing a call to this tool (its arguments are still coming).</summary>
    public static StreamPart ToolStart(string name) => new() { Type = "toolStart", Name = name };
    /// <summary>The reply stopped at the output token limit.</summary>
    public static StreamPart Cut() => new() { Type = "cut" };
}

/// <summary>The part of puter.ai.chat the assistant uses: messages and options in, parts or a whole reply out.</summary>
public sealed class PuterAI
{
    public Func<List<JsonObject>, Dictionary<string, object?>, Task<object?>>? Chat { get; set; }
}

public static class Ai
{
    /// <summary>An Error for whatever the SDK threw (it often throws a plain { error: { message } } object).</summary>
    public static Exception AiError(object? e)
    {
        if (e is Exception ex) return ex;
        var o = e as JsonObject;
        var errorNode = o?["error"];
        var inner = errorNode is JsonObject eo ? eo : o;
        string message = "";
        if (inner is not null && JsonUtil.Str(inner["message"]) is { Length: > 0 } im) message = im;
        else if (errorNode is not null && JsonUtil.Str(errorNode) is { Length: > 0 } es) message = es;
        else if (e is JsonValue ev && JsonUtil.Str(ev) is { Length: > 0 } sv) message = sv;
        if (message.Length == 0) message = "The AI service did not answer";
        string? code = null;
        if (inner is not null && JsonUtil.Str(inner["code"]) is { Length: > 0 } ic) code = ic;
        else if (o is not null && JsonUtil.Str(o["code"]) is { Length: > 0 } oc) code = oc;
        return new AiException(message) { Code = code };
    }

    private static readonly HashSet<string> TRANSIENT_CODES = new()
    {
        "upstream_provider_unavailable", "upstream_failed", "upstream_timeout", "upstream_rate_limited", "network_error", "request_timeout",
    };

    private static readonly HashSet<string> FATAL_CODES = new()
    {
        "upstream_bad_request", "upstream_credits_exhausted", "upstream_auth_failed", "permission_denied", "insufficient_funds", "auth_canceled", "auth_required", "puter_unavailable",
    };

    private static readonly string[] TRANSIENT_WORDS =
    {
        "overloaded", "rate limit", "too many requests", "service unavailable", "provider unavailable", "all ai providers failed", "bad gateway", "gateway timeout", "internal server error",
        "timeout", "timed out", "failed to fetch", "network", "connection", "socket hang up", "econnreset", "did not answer",
    };

    /// <summary>
    /// Whether a failed request is worth sending again unchanged: the service was
    /// busy, rate limited, timed out or the connection dropped. Only these are
    /// retried; anything else (no funds, a refused request, a prompt too long)
    /// would fail the same way again.
    /// </summary>
    public static bool IsTransientError(Exception? e)
    {
        if (e is null) return false;
        var name = (e as AiException)?.Name;
        if (name == "AbortError" || e is OperationCanceledException) return false;
        var code = (e as AiException)?.Code ?? "";
        if (TRANSIENT_CODES.Contains(code)) return true;
        if (FATAL_CODES.Contains(code)) return false;
        var text = (e.Message ?? "").ToLowerInvariant();
        if (Regex.IsMatch(text, "insufficient|credit|funds|balance|too long|context|invalid|not supported|unsupported")) return false;
        // Status codes stand alone: a token count such as 5000 is not a 500.
        if (Regex.IsMatch(text, @"\b(408|429|500|502|503|504|529)\b")) return true;
        return TRANSIENT_WORDS.Any(k => text.Contains(k));
    }

    /// <summary>A tool call's arguments, which may come as JSON text; unreadable text is marked, not taken for no arguments.</summary>
    public static JsonObject ToolInput(JsonNode? input)
    {
        if (input is JsonValue jv && JsonUtil.Str(jv) is { } s)
        {
            if (string.IsNullOrWhiteSpace(s)) return new JsonObject();
            try
            {
                var v = JsonNode.Parse(s);
                return v as JsonObject ?? new JsonObject();
            }
            catch
            {
                return new JsonObject { ["__unreadable"] = s };
            }
        }
        return input is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
    }

    public static bool ReachedLimit(JsonObject? usage, int? max)
    {
        if (max is not int m || m == 0) return false;
        var v = usage?["output_tokens"] ?? usage?["completion_tokens"];
        return JsonUtil.Number(v) is double n && n >= m;
    }

    /// <summary>Whether a stream's closing usage line says the reply stopped at the output limit.</summary>
    public static bool StoppedAtLimit(JsonObject part, int? max)
    {
        return JsonUtil.Str(part["stopReason"]) == "max_tokens" || JsonUtil.Str(part["finish_reason"]) == "length" || ReachedLimit(part["usage"] as JsonObject, max);
    }

    private static int callSeq;

    public static string NewCallId()
    {
        // Date.now().toString(36) and (++callSeq).toString(36)
        return $"call_{ToBase36((long)Puter.NowMs())}_{ToBase36(++callSeq)}";
    }

    private static string ToBase36(long v)
    {
        if (v == 0) return "0";
        var neg = v < 0;
        var u = neg ? (ulong)(-v) : (ulong)v;
        var sb = new StringBuilder();
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        while (u > 0)
        {
            sb.Insert(0, digits[(int)(u % 36)]);
            u /= 36;
        }
        if (neg) sb.Insert(0, '-');
        return sb.ToString();
    }

    private static bool HasLoneSurrogate(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true;
                i++;
            }
            else if (char.IsLowSurrogate(c)) return true;
        }
        return false;
    }

    private static string ReplaceLoneSurrogates(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb.Append(c).Append(s[i + 1]);
                    i++;
                }
                else sb.Append((char)0xFFFD);
            }
            else if (char.IsLowSurrogate(c)) sb.Append((char)0xFFFD);
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The value with half characters replaced by U+FFFD. Text cut to a length
    /// (old tool results, long files, names) can end in half of an emoji, and the
    /// API refuses a request holding one as invalid JSON; the cut message stays
    /// in the conversation, so every later request would fail the same way.
    /// Unchanged parts are returned as they are.
    /// </summary>
    public static T WellFormed<T>(T value) => (T)WellFormedObject(value)!;

    private static object? WellFormedObject(object? value)
    {
        if (value is string s) return HasLoneSurrogate(s) ? ReplaceLoneSurrogates(s) : s;
        if (value is JsonValue jv)
        {
            if (JsonUtil.Str(jv) is { } js && HasLoneSurrogate(js)) return JsonValue.Create(ReplaceLoneSurrogates(js));
            return jv;
        }
        if (value is JsonArray arr)
        {
            JsonArray? copy = null;
            for (int i = 0; i < arr.Count; i++)
            {
                var v = arr[i];
                var w = WellFormedObject(v);
                if (!ReferenceEquals(w, v))
                {
                    if (copy is null)
                    {
                        copy = new JsonArray();
                        for (int k = 0; k < i; k++) copy.Add(arr[k]?.DeepClone());
                    }
                    copy.Add(w as JsonNode);
                }
                else if (copy is not null)
                {
                    copy.Add(v?.DeepClone());
                }
            }
            return copy ?? value;
        }
        if (value is JsonObject obj)
        {
            JsonObject? copy = null;
            var keys = obj.Select(kv => kv.Key).ToList();
            foreach (var key in keys)
            {
                var v = obj[key];
                var w = WellFormedObject(v);
                if (!ReferenceEquals(w, v))
                {
                    if (copy is null)
                    {
                        copy = new JsonObject();
                        foreach (var k in keys)
                        {
                            if (k == key) break;
                            copy[k] = obj[k]?.DeepClone();
                        }
                    }
                    copy[key] = w as JsonNode;
                }
                else if (copy is not null)
                {
                    copy[key] = v?.DeepClone();
                }
            }
            return copy ?? value;
        }
        return value;
    }

    /// <summary>The instructions and tools are the same for everyone: cached for an hour.</summary>
    public static readonly JsonObject CACHE_LONG = new() { ["type"] = "ephemeral", ["ttl"] = "1h" };
    public static readonly JsonObject CACHE = new() { ["type"] = "ephemeral" };

    /// <summary>Content as blocks with a cache breakpoint on the last one (an empty text block cannot take one).</summary>
    private static JsonArray? Marked(JsonNode? content, JsonObject cache)
    {
        var blocks = new List<JsonObject>();
        if (JsonUtil.Str(content) is { } s)
        {
            if (s.Length > 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = s });
        }
        else if (content is JsonArray arr)
        {
            foreach (var b in arr)
                if (b is JsonObject bo) blocks.Add(bo);
        }
        if (blocks.Count == 0) return null;
        var last = blocks[^1];
        if (JsonUtil.Str(last["type"]) == "text" && string.IsNullOrEmpty(JsonUtil.Str(last["text"]))) return null;
        var lastCopy = (JsonObject)last.DeepClone();
        lastCopy["cache_control"] = cache.DeepClone();
        var res = new JsonArray();
        for (int i = 0; i < blocks.Count - 1; i++) res.Add(blocks[i].DeepClone());
        res.Add(lastCopy);
        return res;
    }

    /// <summary>
    /// The request with prompt-cache breakpoints (Puter passes them to Claude, and
    /// caches nothing unless asked; Claude takes at most four):
    /// - the instructions, which the tools come before;
    /// - the end of the last finished turn, and on a turn's first request the end
    ///   of the one before. Earlier turns are sent shortened (no snapshot, results
    ///   cut), so they read the same in every later request; a new turn reads them
    ///   from the cache written by the turn before, instead of paying to write the
    ///   whole conversation again;
    /// - the message that started the current turn, anchoring rounds that add more
    ///   blocks than the cache looks back over;
    /// - the newest message, which the next round reads up to.
    /// A tool result goes in Claude's own shape, which keeps the breakpoint: Puter
    /// rebuilds an OpenAI tool message without it. The messages given are not changed.
    /// </summary>
    public static List<JsonObject> WithCacheBreakpoints(List<JsonObject> messages)
    {
        var output = new List<JsonObject>(messages);
        void MarkAt(int index, JsonObject cache)
        {
            if (index < 0 || index >= messages.Count) return;
            var m = messages[index];
            if (m is null) return;
            var role = JsonUtil.Str(m["role"]);
            if (role == "tool")
            {
                // Like an empty text block, an empty result is not given a breakpoint.
                var c = JsonUtil.Str(m["content"]);
                if (string.IsNullOrEmpty(c)) return;
                output[index] = new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = m["tool_call_id"]?.DeepClone(),
                        ["content"] = c,
                        ["cache_control"] = cache.DeepClone(),
                    }),
                };
                return;
            }
            // A breakpoint on a reply's text would sit before its tool calls, not at its end.
            if (role == "assistant" && m["tool_calls"] is JsonArray tc && tc.Count > 0) return;
            var content = Marked(m["content"], cache);
            if (content is not null)
            {
                var copy = (JsonObject)m.DeepClone();
                copy["content"] = content;
                output[index] = copy;
            }
        }
        if (messages.Count > 0 && JsonUtil.Str(messages[0]["role"]) == "system") MarkAt(0, CACHE_LONG);
        // Where each turn starts: a message the user wrote, after the instructions or a finished reply.
        var starts = new List<int>();
        for (int i = 1; i < messages.Count; i++)
        {
            var prev = messages[i - 1];
            var prevRole = JsonUtil.Str(prev["role"]);
            if (JsonUtil.Str(messages[i]["role"]) == "user" && (prevRole == "system" || (prevRole == "assistant" && !(prev["tool_calls"] is JsonArray ptc && ptc.Count > 0)))) starts.Add(i);
        }
        var turn = starts.Count > 0 ? starts[^1] : -1;
        var last = messages.Count - 1;
        // A finished turn ends with the reply before the next turn's start.
        if (turn == last && starts.Count > 2) MarkAt(starts[^2] - 1, CACHE);
        if (starts.Count > 1) MarkAt(turn - 1, CACHE);
        if (turn > 0 && turn < last) MarkAt(turn, CACHE);
        if (last > 0) MarkAt(last, CACHE);
        return output;
    }

    /// <summary>puter.ai.chat, streamed. A reply the SDK hands back whole is yielded in the same pieces.</summary>
    public static async IAsyncEnumerable<StreamPart> PuterChat(List<JsonObject> messages, ChatOptions? opts = null)
    {
        opts ??= new ChatOptions();
        var p = Puter.Sdk();
        if (p?.Ai?.Chat == null)
            throw new AiException("The assistant needs Puter, which is not available right now. Check your connection and reload.") { Code = "puter_unavailable" };
        var options = new Dictionary<string, object?> { ["stream"] = true };
        if (!string.IsNullOrEmpty(opts.Model)) options["model"] = opts.Model;
        // Puter starts a request on the healthiest route that serves the model: after
        // anyone's recent failure on Anthropic's, that is a reseller, which has none of
        // this conversation in its prompt cache and may drop images. Pinned, Anthropic
        // serves first, and Puter still falls back when it fails.
        if (opts.Model?.StartsWith("claude-", StringComparison.Ordinal) == true) options["provider"] = "claude";
        if (opts.Tools is { Count: > 0 })
        {
            options["tools"] = opts.Tools;
            // Puter lets the model call one tool per reply unless asked: independent
            // reads (the part, its edges, a sketch) would each cost a round trip.
            options["parallelToolCalls"] = true;
            // Say when a call begins, not only when it is complete: a sketch of many
            // shapes can take the model a minute to write.
            options["streamToolInput"] = true;
        }
        if (opts.MaxTokens is int mt && mt != 0) options["max_tokens"] = mt;
        if (opts.Signal.CanBeCanceled) options["signal"] = opts.Signal;
        object? res;
        try
        {
            res = await p.Ai.Chat(WellFormed(WithCacheBreakpoints(messages)), options);
        }
        catch (Exception e)
        {
            throw AiError(e);
        }
        if (res is IAsyncEnumerable<object?> stream)
        {
            var ct = opts.Signal;
            var en = stream.GetAsyncEnumerator(ct);
            var ended = 0;
            void End()
            {
                // The stream is ended directly as well: a generator's dispose waits for the part it is waiting on,
                // and a long tool call can stream nothing for a minute.
                if (Interlocked.Exchange(ref ended, 1) != 0) return;
                try { _ = en.DisposeAsync(); } catch { /* already gone */ }
            }
            using var abortReg = ct.CanBeCanceled ? ct.Register(End) : default;
            try
            {
                if (ct.IsCancellationRequested) End();
                while (true)
                {
                    JsonObject? part = null;
                    var stop = false;
                    try
                    {
                        if (await en.MoveNextAsync()) part = en.Current as JsonObject;
                        else stop = true;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        stop = true;
                    }
                    catch (Exception e)
                    {
                        throw AiError(e);
                    }
                    if (stop) break;
                    if (part is null) continue;
                    var type = JsonUtil.Str(part["type"]);
                    if (type == "error" || (JsonUtil.Bool(part["success"]) == false && part["error"] is not null && JsonUtil.Truthy(part["error"])))
                        throw AiError(part["error"] ?? part);
                    if (type == "tool_use")
                    {
                        yield return StreamPart.Tool(JsonUtil.Str(part["id"]) ?? NewCallId(), JsonUtil.Str(part["name"]) ?? "", ToolInput(part["input"]));
                    }
                    else if (type == "tool_use_start")
                    {
                        yield return StreamPart.ToolStart(JsonUtil.Str(part["name"]) ?? "");
                    }
                    else if (type == "usage")
                    {
                        // Puter ends a reply the account's credits ran out during as if it reached the length limit.
                        if (part["metadata"] is JsonObject meta && JsonUtil.Truthy(meta["usage_limited"]))
                            throw new AiException("Your Puter account ran out of AI credits, so the reply stopped.") { Code = "insufficient_funds" };
                        if (StoppedAtLimit(part, opts.MaxTokens)) yield return StreamPart.Cut();
                    }
                    else if (type != "reasoning" && JsonUtil.Str(part["text"]) is { Length: > 0 } pt)
                    {
                        yield return StreamPart.TextPart(pt);
                    }
                }
            }
            finally
            {
                abortReg.Dispose();
                if (Interlocked.Exchange(ref ended, 1) == 0)
                {
                    try { await en.DisposeAsync(); } catch { /* the consumer may be gone */ }
                }
            }
            yield break;
        }
        if (res is JsonObject pre && JsonUtil.Bool(pre["success"]) == false) throw AiError(pre["error"] ?? pre);
        var message = res is JsonObject ro && ro["message"] is JsonObject mo ? mo : new JsonObject();
        string text = "";
        if (res is JsonValue rv && JsonUtil.Str(rv) is { } rs)
        {
            text = rs;
        }
        else
        {
            var content = message["content"];
            if (JsonUtil.Str(content) is { } cs) text = cs;
            else if (content is JsonArray ca)
            {
                var sb = new StringBuilder();
                foreach (var c in ca)
                {
                    if (c is JsonValue cv && JsonUtil.Str(cv) is { } one) sb.Append(one);
                    else if (c is JsonObject co && JsonUtil.Str(co["text"]) is { } ct2) sb.Append(ct2);
                }
                text = sb.ToString();
            }
        }
        if (text.Length > 0) yield return StreamPart.TextPart(text);
        if (message["tool_calls"] is JsonArray tcs)
        {
            foreach (var c in tcs)
            {
                if (c is not JsonObject call) continue;
                var fn = call["function"] as JsonObject;
                yield return StreamPart.Tool(JsonUtil.Str(call["id"]) ?? NewCallId(), JsonUtil.Str(fn?["name"]) ?? "", ToolInput(fn?["arguments"]));
            }
        }
        if (res is JsonObject rr && (JsonUtil.Str(rr["finish_reason"]) == "length" || JsonUtil.Str(rr["stop_reason"]) == "max_tokens" || JsonUtil.Str(message["stop_reason"]) == "max_tokens" || ReachedLimit(rr["usage"] as JsonObject, opts.MaxTokens)))
            yield return StreamPart.Cut();
    }
}
