using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Ledger;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Infrastructure.Services.Gemini;

public class GeminiClient : IGeminiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _options;
    private readonly ILogger<GeminiClient> _logger;

    public GeminiClient(
        HttpClient httpClient,
        IOptions<GeminiOptions> options,
        ILogger<GeminiClient> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    // ───────────────────────── المسار الجديد: Function Calling ─────────────────────────

    public async Task<AssistantPlan> PlanAsync(
        string text,
        AssistantContext context,
        IReadOnlyList<ChatMessageDto> history,
        SessionState? state,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _logger.LogWarning("Gemini API key is not configured.");
            return UnknownPlan("KEY_NOT_CONFIGURED");
        }

        // أسماء العملاء ما بتتبعتش لـ Gemini: المطابقة بتتم محلياً.
        var promptText = BuildContextPrompt(text, context, history, state, includeContacts: false);

        var requestBody = new
        {
            systemInstruction = new { parts = new[] { new { text = GeminiPlannerPrompt.Text } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = promptText } } } },
            tools = new object[] { new { functionDeclarations = GeminiTools.Declarations } },
            toolConfig = new { functionCallingConfig = new { mode = "AUTO" } },
            generationConfig = new { temperature = 0.1 }
        };

        var (json, failure) = await SendAsync(requestBody, cancellationToken);
        if (json == null) return UnknownPlan(failure);

        return ParsePlanResponse(json);
    }

    private AssistantPlan ParsePlanResponse(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                return UnknownPlan(null);

            if (!candidates[0].TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts))
                return UnknownPlan(null);

            var plan = new AssistantPlan();
            var sayText = new StringBuilder();

            foreach (var part in parts.EnumerateArray())
            {
                // تجاهل أجزاء "التفكير" لو الموديل رجّعها
                if (part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True)
                    continue;

                if (part.TryGetProperty("functionCall", out var fc))
                {
                    var name = fc.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    JsonElement args = fc.TryGetProperty("args", out var a) ? a.Clone() : default;

                    if (name == "perform_action")
                    {
                        if (args.ValueKind == JsonValueKind.Object)
                        {
                            var action = MapParsed(args.Deserialize<GeminiParsedModel>(JsonOptions));
                            plan.Actions.Add(action);
                            plan.OrderedItems.Add(new PlanItem { Action = action });
                        }
                    }
                    else if (name is "create_contact" or "set_contact_vip" or "update_contact_phone" or "update_contact_name" or "create_transaction" or "pay_installment" or "delete_transaction")
                    {
                        if (args.ValueKind == JsonValueKind.Object)
                        {
                            var action = MapWriteToolToAction(name, args);
                            plan.Actions.Add(action);
                            plan.OrderedItems.Add(new PlanItem { Action = action });
                        }
                    }
                    else if (!string.IsNullOrEmpty(name))
                    {
                        var tool = new ToolCall { Name = name, Args = args };
                        plan.Tools.Add(tool);
                        plan.OrderedItems.Add(new PlanItem { Tool = tool });
                    }
                }
                else if (part.TryGetProperty("text", out var t))
                {
                    sayText.Append(t.GetString());
                }
            }

            plan.Action = plan.Actions.FirstOrDefault();

            if (plan.Tools.Count == 0 && plan.Action == null)
            {
                if (sayText.Length > 0) plan.Say = sayText.ToString();
                else return UnknownPlan(null);
            }

            return plan;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse Gemini plan JSON.");
            return UnknownPlan(null);
        }
    }

    private static AssistantPlan UnknownPlan(string? note) => new()
    {
        Action = new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0, Notes = note }
    };

    // ───────────────────────── المسار القديم (تصنيف أمر واحد) ─────────────────────────

    public async Task<ParsedCommand> ParseCommandAsync(
        string text,
        AssistantContext context,
        IReadOnlyList<ChatMessageDto> history,
        SessionState? state,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _logger.LogWarning("Gemini API key is not configured.");
            return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0, Notes = "KEY_NOT_CONFIGURED" };
        }

        var promptContextText = BuildContextPrompt(text, context, history, state, includeContacts: true);

        var requestBody = new
        {
            systemInstruction = new { parts = new[] { new { text = GeminiPrompts.SystemPrompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = promptContextText } } } },
            generationConfig = new
            {
                temperature = 0.1,
                responseMimeType = "application/json",
                responseSchema = GetResponseSchema()
            }
        };

        var (json, failure) = await SendAsync(requestBody, cancellationToken);
        if (json == null)
            return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0, Notes = failure };

        return ParseGeminiResponse(json);
    }

    // ───────────────────────── إرسال الطلب (مشترك) ─────────────────────────

    private string RequestUrl(string? modelOverride = null)
    {
        var model = !string.IsNullOrWhiteSpace(modelOverride)
            ? modelOverride
            : !string.IsNullOrWhiteSpace(_options.Model) ? _options.Model : "gemini-3.5-flash-lite";
        return $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";
    }

    private async Task<(string? Json, string? Failure)> SendAsync(
        object requestBody,
        CancellationToken cancellationToken,
        string? modelOverride = null)
    {
        var requestUrl = RequestUrl(modelOverride);
        var maxRetries = Math.Max(0, _options.MaxRetries);
        var timeoutSeconds = _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : 15;

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

                using var request = new HttpRequestMessage(HttpMethod.Post, requestUrl)
                {
                    Content = JsonContent.Create(requestBody)
                };
                // المفتاح في الـ header عشان ما يظهرش في الـ logs
                request.Headers.Add("x-goog-api-key", _options.ApiKey);

                using var response = await _httpClient.SendAsync(request, cts.Token);

                if (!response.IsSuccessStatusCode)
                {
                    var statusCode = (int)response.StatusCode;
                    _logger.LogWarning("Gemini API returned status {StatusCode}. Attempt {Attempt}/{Max}",
                        statusCode, attempt + 1, maxRetries + 1);

                    if ((statusCode == 429 || statusCode >= 500) && attempt < maxRetries)
                    {
                        await Task.Delay(1000 * (attempt + 1), cancellationToken);
                        continue;
                    }
                    return (null, $"GEMINI_ERROR_{statusCode}");
                }

                return (await response.Content.ReadAsStringAsync(cts.Token), null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Gemini request timed out. Attempt {Attempt}/{Max}", attempt + 1, maxRetries + 1);
                if (attempt < maxRetries)
                {
                    await Task.Delay(1000 * (attempt + 1), cancellationToken);
                    continue;
                }
                return (null, "GEMINI_TIMEOUT");
            }
            catch (OperationCanceledException)
            {
                throw; // المستخدم هو اللي لغى الطلب
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error calling Gemini. Attempt {Attempt}/{Max}", attempt + 1, maxRetries + 1);
                if (attempt < maxRetries)
                {
                    await Task.Delay(1000 * (attempt + 1), cancellationToken);
                    continue;
                }
                return (null, "GEMINI_EXCEPTION");
            }
        }

        return (null, "GEMINI_FAILED");
    }

    // ───────────────────────── مسح الدفتر (Vision) ─────────────────────────

    public async Task<LedgerScanResponse> ScanLedgerAsync(
        byte[] imageBytes,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new InvalidOperationException("Gemini API key is not configured.");

        var requestBody = new
        {
            systemInstruction = new
            {
                parts = new[]
                {
                    new
                    {
                        text = "أنت قارئ دفتر ديون مصري مكتوب بخط اليد أو مطبوع. " +
                               "استخرج كل سطر دين لوحده: اسم العميل، رقم الموبايل لو مكتوب، المبلغ الإجمالي، " +
                               "عدد الأقساط وقيمة القسط لو مكتوبين، وتاريخ الاستحقاق بصيغة YYYY-MM-DD لو واضح. " +
                               "operationType: \"sale\" لو العميل مديون للمحل (بيع بالأجل / عليه مبلغ)، " +
                               "\"purchase\" لو المحل مديون للشخص (شراء بالأجل / له مبلغ عند المحل)، " +
                               "ولو اتجاه الدين مش واضح من الصفحة سيبه null — ممنوع التخمين. " +
                               "ممنوع تخترع أي قيمة: اللي مش مقروء بوضوح سيبه null. " +
                               "حوّل الأرقام العربية لأرقام عادية، والمبالغ بالجنيه. " +
                               "confidence من 0 إلى 1 حسب وضوح السطر. ارجع JSON فقط."
                    }
                }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new object[]
                    {
                        new { text = "اقرأ سطور الديون من صورة الدفتر دي." },
                        new
                        {
                            inlineData = new
                            {
                                mimeType,
                                data = Convert.ToBase64String(imageBytes)
                            }
                        }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0.0,
                responseMimeType = "application/json",
                responseSchema = LedgerResponseSchema()
            }
        };

        var (json, failure) = await SendAsync(requestBody, cancellationToken);
        if (json == null)
            throw new InvalidOperationException($"Gemini ledger scan failed: {failure}");

        return ParseLedgerResponse(json);
    }

    private LedgerScanResponse ParseLedgerResponse(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0 ||
            !candidates[0].TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) || parts.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Gemini ledger scan returned no candidates.");
        }

        string? text = null;
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                continue;
            if (part.TryGetProperty("text", out var textElement))
                text = textElement.GetString();
        }

        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Gemini ledger scan returned empty text.");

        // التنضيف الصارم بيحصل في LedgerScanService — هنا تحويل خام بس
        var parsed = JsonSerializer.Deserialize<LedgerScanResponse>(text, JsonOptions);
        return parsed ?? new LedgerScanResponse();
    }

    private static object LedgerResponseSchema()
    {
        return new
        {
            type = "OBJECT",
            properties = new
            {
                lines = new
                {
                    type = "ARRAY",
                    items = new
                    {
                        type = "OBJECT",
                        properties = new
                        {
                            customerName = new { type = "STRING" },
                            phoneNumber = new { type = "STRING", nullable = true },
                            operationType = new
                            {
                                type = "STRING",
                                nullable = true,
                                @enum = new[] { "sale", "purchase" }
                            },
                            amount = new { type = "NUMBER", nullable = true },
                            installmentsCount = new { type = "INTEGER", nullable = true },
                            installmentAmount = new { type = "NUMBER", nullable = true },
                            dueDate = new { type = "STRING", nullable = true },
                            confidence = new { type = "NUMBER" },
                            note = new { type = "STRING", nullable = true }
                        },
                        required = new[] { "customerName", "confidence" }
                    }
                }
            },
            required = new[] { "lines" }
        };
    }

    // ───────────────────────── النطق الصوتي (TTS) ─────────────────────────

    public async Task<byte[]> SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new InvalidOperationException("Gemini API key is not configured.");

        var ttsModel = !string.IsNullOrWhiteSpace(_options.TtsModel)
            ? _options.TtsModel
            : "gemini-3.8-flash-lite-tts";
        var voice = !string.IsNullOrWhiteSpace(_options.TtsVoice) ? _options.TtsVoice : "Kore";

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = $"انطق النص ده بالعامية المصرية بوضوح وهدوء: {text}" } }
                }
            },
            generationConfig = new
            {
                responseModalities = new[] { "AUDIO" },
                speechConfig = new
                {
                    voiceConfig = new
                    {
                        prebuiltVoiceConfig = new { voiceName = voice }
                    }
                }
            }
        };

        var (json, failure) = await SendAsync(requestBody, cancellationToken, ttsModel);
        if (json == null)
            throw new InvalidOperationException($"Gemini TTS failed: {failure}");

        return ParseSpeechResponse(json);
    }

    private static byte[] ParseSpeechResponse(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0 ||
            !candidates[0].TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts))
        {
            throw new InvalidOperationException("Gemini TTS returned no audio.");
        }

        foreach (var part in parts.EnumerateArray())
        {
            if (!part.TryGetProperty("inlineData", out var inlineData))
                continue;

            var mimeType = inlineData.TryGetProperty("mimeType", out var mime)
                ? mime.GetString() ?? string.Empty
                : string.Empty;
            var data = inlineData.TryGetProperty("data", out var dataElement)
                ? dataElement.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(data))
                continue;

            var audioBytes = Convert.FromBase64String(data);

            // لو الرد WAV جاهز رجّعه زي ما هو، غير كده PCM خام محتاج ترويسة WAV
            if (mimeType.Contains("wav", StringComparison.OrdinalIgnoreCase) ||
                (audioBytes.Length > 4 &&
                 audioBytes[0] == (byte)'R' && audioBytes[1] == (byte)'I' &&
                 audioBytes[2] == (byte)'F' && audioBytes[3] == (byte)'F'))
            {
                return audioBytes;
            }

            return WrapPcmAsWav(audioBytes, ParseSampleRate(mimeType));
        }

        throw new InvalidOperationException("Gemini TTS returned no audio data.");
    }

    private static int ParseSampleRate(string mimeType)
    {
        // مثال: audio/L16;codec=pcm;rate=24000
        foreach (var segment in mimeType.Split(';'))
        {
            var trimmed = segment.Trim();
            if (trimmed.StartsWith("rate=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(trimmed["rate=".Length..], out var rate) && rate > 0)
            {
                return rate;
            }
        }

        return 24000;
    }

    /// <summary>تغليف PCM (16-bit، قناة واحدة) في WAV قياسي يقدر الموبايل يشغله.</summary>
    private static byte[] WrapPcmAsWav(byte[] pcm, int sampleRate)
    {
        const short channels = 1;
        const short bitsPerSample = 16;
        var byteRate = sampleRate * channels * bitsPerSample / 8;
        var blockAlign = (short)(channels * bitsPerSample / 8);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcm.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
        writer.Flush();
        return stream.ToArray();
    }

    // ───────────────────────── بناء السياق ─────────────────────────

    private static string BuildContextPrompt(
        string userText,
        AssistantContext context,
        IReadOnlyList<ChatMessageDto> history,
        SessionState? state,
        bool includeContacts)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"[CurrentDateTime]: {context.CurrentDateTime:yyyy-MM-dd HH:mm:ss} (Egypt Local Time)");

        if (includeContacts && context.Contacts.Count > 0)
        {
            var contactNames = string.Join(" | ", context.Contacts.Select(c => c.Name));
            sb.AppendLine($"[UserContacts]: {contactNames}");
        }

        if (state?.PendingAction != null)
        {
            var pa = state.PendingAction;
            sb.AppendLine($"[PendingAction]: ActionId={pa.ActionId}, Intent={pa.Intent}, Status={pa.Status}, Contact={pa.Payload.ContactName}, Amount={pa.Payload.Amount}, MissingFields=[{string.Join(", ", pa.MissingFields)}]");
        }

        if (state?.PendingChoice != null && state.PendingChoice.Options.Count > 0)
        {
            var options = string.Join(" | ", state.PendingChoice.Options.Select(o => $"{o.Index}: {o.Name}"));
            sb.AppendLine($"[PendingChoices]: {options}");
        }

        if (state?.LastQuery != null)
        {
            sb.AppendLine($"[LastQuery]: Intent={state.LastQuery.Intent}, Contact={state.LastQuery.ContactName}");
        }

        if (state?.LastResultRefs != null && state.LastResultRefs.Items.Count > 0)
        {
            var items = string.Join(" | ", state.LastResultRefs.Items.Select(i => $"{i.ContactName}: {i.Amount}"));
            sb.AppendLine($"[LastResultRefs]: Category={state.LastResultRefs.Category}, Items=[{items}]");
        }

        if (history.Count > 0)
        {
            sb.AppendLine("[ConversationHistory]:");
            foreach (var msg in history)
                sb.AppendLine($"- {msg.Role}: {msg.Text}");
        }

        sb.AppendLine($"[LatestUserMessage]: {userText}");
        return sb.ToString();
    }

    // ───────────────────────── تحليل الردود ─────────────────────────

    private ParsedCommand ParseGeminiResponse(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0 };

            var firstCandidate = candidates[0];
            if (!firstCandidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.GetArrayLength() == 0)
                return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0 };

            var textPart = parts[0].GetProperty("text").GetString();
            if (string.IsNullOrWhiteSpace(textPart))
                return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0 };

            var parsed = JsonSerializer.Deserialize<GeminiParsedModel>(textPart, JsonOptions);
            return MapParsed(parsed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse Gemini output JSON.");
            return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0 };
        }
    }

    private static ParsedCommand MapParsed(GeminiParsedModel? parsed)
    {
        if (parsed == null)
            return new ParsedCommand { Intent = AssistantIntent.Unknown, Confidence = 0.0 };

        return new ParsedCommand
        {
            Intent = Enum.TryParse<AssistantIntent>(parsed.Intent, true, out var intent) ? intent : AssistantIntent.Unknown,
            FollowUpType = Enum.TryParse<FollowUpType>(parsed.FollowUpType, true, out var followUp) ? followUp : FollowUpType.None,
            TransactionType = Enum.TryParse<TransactionType>(parsed.TransactionType, true, out var txType) ? txType : null,
            PaymentMethod = Enum.TryParse<PaymentMethod>(parsed.PaymentMethod, true, out var pm) ? pm : null,
            ContactName = parsed.ContactName,
            Amount = parsed.Amount,
            DueDate = ParseDate(parsed.DueDate),
            Notes = parsed.Notes,
            SelectedOptionIndex = parsed.SelectedOptionIndex,
            Confidence = parsed.Confidence > 0 ? parsed.Confidence : 1.0,
            PhoneNumber = parsed.PhoneNumber,
            IsVip = parsed.IsVip,
            NewName = parsed.NewName,
            IsInstallment = parsed.IsInstallment,
            InstallmentsCount = parsed.InstallmentsCount,
            FirstInstallmentDate = ParseDate(parsed.FirstInstallmentDate)
        };
    }

    private static ParsedCommand MapWriteToolToAction(string toolName, JsonElement args)
    {
        var cmd = new ParsedCommand { FollowUpType = FollowUpType.None, Confidence = 1.0 };
        switch (toolName)
        {
            case "create_contact":
                cmd.Intent = AssistantIntent.CreateContact;
                cmd.ContactName = GetStr(args, "name");
                cmd.PhoneNumber = GetStr(args, "phone");
                cmd.IsVip = GetBool(args, "is_vip");
                break;

            case "set_contact_vip":
                cmd.Intent = AssistantIntent.SetContactVip;
                cmd.ContactName = GetStr(args, "contact_name");
                cmd.IsVip = GetBool(args, "is_vip") ?? true;
                break;

            case "update_contact_phone":
                cmd.Intent = AssistantIntent.UpdateContactPhone;
                cmd.ContactName = GetStr(args, "contact_name");
                cmd.PhoneNumber = GetStr(args, "phone");
                break;

            case "update_contact_name":
                cmd.Intent = AssistantIntent.UpdateContactName;
                cmd.ContactName = GetStr(args, "contact_name");
                cmd.NewName = GetStr(args, "new_name");
                break;

            case "create_transaction":
                cmd.Intent = AssistantIntent.CreateTransaction;
                cmd.TransactionType = Enum.TryParse<TransactionType>(GetStr(args, "type"), true, out var tt) ? tt : TransactionType.Sale;
                var pmStr = GetStr(args, "payment_method");
                if (string.Equals(pmStr, "Installments", StringComparison.OrdinalIgnoreCase))
                {
                    cmd.IsInstallment = true;
                    cmd.PaymentMethod = PaymentMethod.Deferred;
                    var modeStr = GetStr(args, "installment_mode");
                    cmd.InstallmentPlanMode = Enum.TryParse<InstallmentPlanMode>(modeStr, true, out var ipm) ? ipm : InstallmentPlanMode.Automatic;
                    cmd.InstallmentsCount = GetInt(args, "installments_count");
                    cmd.FirstInstallmentDate = ParseDate(GetStr(args, "first_installment_date"));
                    var intvStr = GetStr(args, "interval");
                    cmd.InstallmentFrequency = Enum.TryParse<InstallmentFrequency>(intvStr, true, out var freq) ? freq : InstallmentFrequency.Monthly;
                }
                else if (!string.IsNullOrWhiteSpace(pmStr) && Enum.TryParse<PaymentMethod>(pmStr, true, out var pm))
                {
                    cmd.PaymentMethod = pm;
                }
                cmd.ContactName = GetStr(args, "contact_name");
                cmd.Amount = GetDec(args, "amount");
                cmd.DueDate = ParseDate(GetStr(args, "date"));
                cmd.Notes = GetStr(args, "notes");
                break;

            case "pay_installment":
                cmd.Intent = AssistantIntent.MarkInstallmentPaid;
                cmd.ContactName = GetStr(args, "contact_name");
                var txIdStr = GetStr(args, "transaction_id");
                if (Guid.TryParse(txIdStr, out var txG)) cmd.TransactionId = txG;
                cmd.Amount = GetDec(args, "amount");
                break;

            case "delete_transaction":
                cmd.Intent = AssistantIntent.DeleteTransaction;
                cmd.ContactName = GetStr(args, "contact_name");
                var delTxIdStr = GetStr(args, "transaction_id");
                if (Guid.TryParse(delTxIdStr, out var delTxG)) cmd.TransactionId = delTxG;
                cmd.DueDate = ParseDate(GetStr(args, "date"));
                cmd.Amount = GetDec(args, "amount");
                break;
        }
        return cmd;
    }

    private static string? GetStr(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    private static decimal? GetDec(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v))
        {
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
            if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var ds)) return ds;
        }
        return null;
    }

    private static int? GetInt(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v))
        {
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var @is)) return @is;
        }
        return null;
    }

    private static bool? GetBool(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v))
        {
            if (v.ValueKind is JsonValueKind.True) return true;
            if (v.ValueKind is JsonValueKind.False) return false;
            if (v.ValueKind == JsonValueKind.String) return bool.TryParse(v.GetString(), out var b) ? b : null;
        }
        return null;
    }

    private static DateTime? ParseDate(string? dateStr)
    {
        if (string.IsNullOrWhiteSpace(dateStr))
            return null;

        // Invariant: عشان إعدادات لغة السيرفر ما تغيّرش نتيجة التحليل
        if (DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;

        return null;
    }

    private static object GetResponseSchema()
    {
        return new
        {
            type = "OBJECT",
            properties = new
            {
                intent = new
                {
                    type = "STRING",
                    @enum = new[]
                    {
                        "SalesToday", "SalesRange", "ContactBalance", "ListOverdueInstallments",
                        "ListDueToday", "TotalDebts", "CreateTransaction", "RecordPayment",
                        "MarkInstallmentPaid", "SendReminder", "Unknown"
                    }
                },
                followUpType = new
                {
                    type = "STRING",
                    @enum = new[]
                    {
                        "None", "FillMissing", "ModifyPending", "SelectOption",
                        "RepeatLastQuery", "ApplyToLastResults", "CancelPending"
                    }
                },
                transactionType = new
                {
                    type = "STRING",
                    @enum = new[] { "Sale", "Purchase", "InstallmentCollection", "InstallmentPayment" }
                },
                paymentMethod = new
                {
                    type = "STRING",
                    @enum = new[] { "Cash", "BankTransfer", "Deferred" }
                },
                contactName = new { type = "STRING" },
                amount = new { type = "NUMBER" },
                dueDate = new { type = "STRING" },
                notes = new { type = "STRING" },
                selectedOptionIndex = new { type = "INTEGER" },
                confidence = new { type = "NUMBER" }
            },
            required = new[] { "intent", "followUpType", "confidence" }
        };
    }

    private class GeminiParsedModel
    {
        public string? Intent { get; set; }
        public string? FollowUpType { get; set; }
        public string? TransactionType { get; set; }
        public string? PaymentMethod { get; set; }
        public string? ContactName { get; set; }
        public decimal? Amount { get; set; }
        public string? DueDate { get; set; }
        public string? Notes { get; set; }
        public int? SelectedOptionIndex { get; set; }
        public double Confidence { get; set; }
        public string? PhoneNumber { get; set; }
        public bool? IsVip { get; set; }
        public string? NewName { get; set; }
        public bool? IsInstallment { get; set; }
        public int? InstallmentsCount { get; set; }
        public string? FirstInstallmentDate { get; set; }
    }
}
