using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Windows.AI;
using Microsoft.Windows.AI.Text;

internal static class Program
{
    private const string ModelId = "phi-silica";
    private static readonly SemaphoreSlim InferenceLock = new(1, 1);
    private static LanguageModel? _model;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref uint packageFamilyNameLength, StringBuilder? packageFamilyName);

    private static (bool HasIdentity, string FamilyName) CheckPackageIdentity()
    {
        uint len = 0;
        int rc = GetCurrentPackageFamilyName(ref len, null);
        if (rc == 122 && len > 0) // ERROR_INSUFFICIENT_BUFFER
        {
            var sb = new StringBuilder((int)len);
            rc = GetCurrentPackageFamilyName(ref len, sb);
            if (rc == 0) return (true, sb.ToString());
        }
        return (false, "");
    }

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        int port = 11435;
        bool statusOnly = false;
        bool prepareOnly = false;
        string? oneShotPrompt = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--status": statusOnly = true; break;
                case "--prepare": prepareOnly = true; break;
                case "--prompt" when i + 1 < args.Length: oneShotPrompt = args[++i]; break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[++i], out int p): port = p; break;
            }
        }

        var (hasId, pfn) = CheckPackageIdentity();
        var state = LanguageModel.GetReadyState();
        Console.WriteLine($"PackageIdentity={hasId} PFN={pfn} ReadyState={state}");

        if (args.Contains("--diag"))
        {
            try { Console.WriteLine("TextRecognizer=" + Microsoft.Windows.AI.Imaging.TextRecognizer.GetReadyState()); } catch (Exception ex) { Console.WriteLine("TR EX: " + ex.Message); }
            try { Console.WriteLine("ImageDesc=" + Microsoft.Windows.AI.Imaging.ImageDescriptionGenerator.GetReadyState()); } catch (Exception ex) { Console.WriteLine("ID EX: " + ex.Message); }
            try {
                var r = await LanguageModel.EnsureReadyAsync();
                Console.WriteLine($"ForceEnsure Status={r.Status} Err=0x{(r.ExtendedError?.HResult ?? 0):X8} {r.ExtendedError?.Message}");
            } catch (Exception ex) {
                Console.WriteLine($"ForceEnsure EX: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            }
            try {
                using var lm = await LanguageModel.CreateAsync();
                Console.WriteLine("CreateAsync SUCCEEDED!");
            } catch (Exception ex) {
                Console.WriteLine($"CreateAsync EX: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            }
            return 0;
        }
        if (statusOnly) return 0;

        if (prepareOnly)
        {
            if (state == AIFeatureReadyState.NotReady)
            {
                Console.WriteLine("Calling LanguageModel.EnsureReadyAsync()...");
                var op = LanguageModel.EnsureReadyAsync();
                op.Progress = (_, progress) => Console.WriteLine($"PrepareProgress={progress:P1}");
                var res = await op;
                Console.WriteLine($"EnsureReadyResult={res.Status} ExtendedError={res.ExtendedError?.Message}");
                state = LanguageModel.GetReadyState();
                Console.WriteLine($"ReadyStateAfter={state}");
            }
            return state == AIFeatureReadyState.Ready ? 0 : 2;
        }

        if (oneShotPrompt != null)
        {
            if (state == AIFeatureReadyState.NotReady)
            {
                var res = await LanguageModel.EnsureReadyAsync();
                if (res.Status != AIFeatureReadyResultState.Success)
                {
                    Console.Error.WriteLine($"EnsureReady failed: {res.Status} {res.ExtendedError}");
                    return 2;
                }
            }
            using var lm = await LanguageModel.CreateAsync();
            var result = await lm.GenerateResponseAsync(oneShotPrompt);
            Console.WriteLine($"Status={result.Status}");
            Console.WriteLine(result.Text);
            return result.Status == LanguageModelResponseStatus.Complete ? 0 : 3;
        }

        return await RunHttpServerAsync(port);
    }

    private static async Task<LanguageModel> GetOrCreateModelAsync()
    {
        if (_model != null) return _model;
        var state = LanguageModel.GetReadyState();
        if (state == AIFeatureReadyState.NotReady)
        {
            var res = await LanguageModel.EnsureReadyAsync();
            if (res.Status != AIFeatureReadyResultState.Success)
                throw new InvalidOperationException($"LanguageModel.EnsureReadyAsync failed: {res.Status} ({res.ExtendedError?.Message})");
        }
        else if (state != AIFeatureReadyState.Ready)
        {
            throw new InvalidOperationException($"Phi Silica is unavailable on this system (ReadyState={state})");
        }
        _model = await LanguageModel.CreateAsync();
        return _model;
    }

    private static (string SystemPrompt, string UserPrompt) BuildPrompts(JsonArray messages)
    {
        var sys = new List<string>();
        var turns = new List<string>();
        foreach (var node in messages)
        {
            if (node is not JsonObject obj) continue;
            string role = obj["role"]?.GetValue<string>() ?? "user";
            string text = ExtractText(obj["content"]);
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (role == "system" || role == "developer") sys.Add(text);
            else turns.Add($"[{role}]\n{text}");
        }
        string userPrompt = turns.Count == 1 && turns[0].StartsWith("[user]\n")
            ? turns[0]["[user]\n".Length..]
            : string.Join("\n\n", turns);
        return (string.Join("\n\n", sys), userPrompt);
    }

    private static string ExtractText(JsonNode? content)
    {
        if (content == null) return "";
        if (content is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        if (content is JsonArray arr)
        {
            var sb = new StringBuilder();
            foreach (var part in arr)
            {
                if (part is JsonObject p && p["text"] is JsonValue tv && tv.TryGetValue<string>(out var ts))
                {
                    if (sb.Length > 0) sb.Append("\n");
                    sb.Append(ts);
                }
            }
            return sb.ToString();
        }
        return content.ToJsonString();
    }

    private static async Task<int> RunHttpServerAsync(int port)
    {
        using var listener = new HttpListener();
        string prefix = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(prefix);
        listener.Start();
        Console.WriteLine($"PhiBridge listening on {prefix}");

        while (true)
        {
            var ctx = await listener.GetContextAsync();
            _ = Task.Run(() => HandleRequestAsync(ctx));
        }
    }

    private static async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            string path = req.Url?.AbsolutePath ?? "/";
            if (req.HttpMethod == "GET" && path == "/health")
            {
                var (hasId, pfn) = CheckPackageIdentity();
                var state = LanguageModel.GetReadyState();
                await WriteJsonAsync(res, 200, new
                {
                    ok = state == AIFeatureReadyState.Ready,
                    has_package_identity = hasId,
                    package_family_name = pfn,
                    ready_state = state.ToString()
                });
                return;
            }
            if (req.HttpMethod == "GET" && (path == "/v1/models" || path == "/models"))
            {
                var state = LanguageModel.GetReadyState();
                await WriteJsonAsync(res, 200, new
                {
                    @object = "list",
                    data = new[]
                    {
                        new
                        {
                            id = ModelId,
                            @object = "model",
                            created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                            owned_by = "microsoft-windows-ai",
                            ready_state = state.ToString()
                        }
                    }
                });
                return;
            }
            if (req.HttpMethod == "POST" && (path == "/v1/chat/completions" || path == "/chat/completions"))
            {
                await HandleChatCompletionsAsync(req, res);
                return;
            }
            await WriteJsonAsync(res, 404, new { error = new { message = $"Not found: {path}", type = "invalid_request_error" } });
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(res, 503, new { error = new { message = ex.Message, type = "server_error" } });
            }
            catch { }
        }
    }

    private static async Task HandleChatCompletionsAsync(HttpListenerRequest req, HttpListenerResponse res)
    {
        using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
        string raw = await reader.ReadToEndAsync();
        var body = JsonNode.Parse(raw) as JsonObject ?? throw new InvalidOperationException("Invalid JSON body");
        var messages = body["messages"] as JsonArray ?? throw new InvalidOperationException("messages array is required");
        bool stream = body["stream"]?.GetValue<bool>() ?? false;
        var (sysPrompt, userPrompt) = BuildPrompts(messages);

        var opts = new LanguageModelOptions();
        if (body["temperature"] is JsonValue tv && tv.TryGetValue<double>(out double temp))
            opts.Temperature = (float)Math.Clamp(temp, 0.0, 2.0);
        if (body["top_p"] is JsonValue tpv && tpv.TryGetValue<double>(out double topP))
            opts.TopP = (float)Math.Clamp(topP, 0.0, 1.0);
        if (body["top_k"] is JsonValue tkv && tkv.TryGetValue<int>(out int topK) && topK > 0)
            opts.TopK = (uint)topK;

        string id = $"chatcmpl-{Guid.NewGuid():N}";
        long created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        await InferenceLock.WaitAsync();
        try
        {
            var lm = await GetOrCreateModelAsync();
            var context = string.IsNullOrWhiteSpace(sysPrompt) ? lm.CreateContext() : lm.CreateContext(sysPrompt);

            if (!stream)
            {
                var result = await lm.GenerateResponseAsync(context, userPrompt, opts);
                if (result.Status != LanguageModelResponseStatus.Complete)
                {
                    await WriteJsonAsync(res, 500, new { error = new { message = $"Phi Silica generation status: {result.Status}", type = "model_error" } });
                    return;
                }
                await WriteJsonAsync(res, 200, new
                {
                    id,
                    @object = "chat.completion",
                    created,
                    model = ModelId,
                    choices = new[]
                    {
                        new
                        {
                            index = 0,
                            message = new { role = "assistant", content = result.Text },
                            finish_reason = "stop"
                        }
                    },
                    usage = new { prompt_tokens = 0, completion_tokens = 0, total_tokens = 0 }
                });
            }
            else
            {
                res.StatusCode = 200;
                res.ContentType = "text/event-stream; charset=utf-8";
                res.Headers["Cache-Control"] = "no-cache";
                res.SendChunked = true;
                using var sw = new StreamWriter(res.OutputStream, new UTF8Encoding(false), leaveOpen: true);

                var op = lm.GenerateResponseAsync(context, userPrompt, opts);
                var writeLock = new object();
                op.Progress = (_, delta) =>
                {
                    if (string.IsNullOrEmpty(delta)) return;
                    var chunk = JsonSerializer.Serialize(new
                    {
                        id,
                        @object = "chat.completion.chunk",
                        created,
                        model = ModelId,
                        choices = new[] { new { index = 0, delta = new { content = delta }, finish_reason = (string?)null } }
                    });
                    lock (writeLock)
                    {
                        sw.Write($"data: {chunk}\n\n");
                        sw.Flush();
                    }
                };
                var result = await op;
                var endChunk = JsonSerializer.Serialize(new
                {
                    id,
                    @object = "chat.completion.chunk",
                    created,
                    model = ModelId,
                    choices = new[] { new { index = 0, delta = new { }, finish_reason = result.Status == LanguageModelResponseStatus.Complete ? "stop" : "error" } }
                });
                lock (writeLock)
                {
                    sw.Write($"data: {endChunk}\n\ndata: [DONE]\n\n");
                    sw.Flush();
                }
                res.OutputStream.Close();
            }
        }
        finally
        {
            InferenceLock.Release();
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int status, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.OutputStream.Close();
    }
}


