using System.Text.Json;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>手写 llama-server chat completions 的请求与响应。不用反射序列化，避免漏登记 AOT 类型。</summary>
internal static class LlamaChatJson
{
    public static byte[] WriteTranscribe(
        string bias,
        string wavBase64,
        string language,
        IReadOnlyList<LoraScale> loras)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteStartArray("messages");
        WriteTextMessage(writer, "system", bias);
        WriteAudioMessage(writer, wavBase64);
        WriteTextMessage(writer, "assistant", "language " + language + "<asr_text>");
        writer.WriteEndArray();
        WriteCommon(writer, loras, maxTokens: null);
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] WriteText(string system, string user, IReadOnlyList<LoraScale> loras, int? maxTokens)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteStartArray("messages");
        WriteTextMessage(writer, "system", system);
        WriteTextMessage(writer, "user", user);
        writer.WriteEndArray();
        WriteCommon(writer, loras, maxTokens);
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] WriteMessages(IReadOnlyList<ChatMessage> messages, IReadOnlyList<LoraScale> loras)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteStartArray("messages");
        foreach (var message in messages)
        {
            WriteTextMessage(writer, message.Role, message.Content);
        }

        writer.WriteEndArray();
        WriteCommon(writer, loras, maxTokens: null);
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// 线上 OpenAI 兼容请求体：只写 <c>model</c> 与 <c>messages</c>。
    /// 不写 temperature、max_tokens、logprobs、top_logprobs、lora：
    /// 采样与长度全交给服务端默认值，避免个别推理模型拒绕非默认参数。
    /// <see cref="WriteCommon"/> 保持原样，不得用于线上。
    /// </summary>
    public static byte[] WriteOnline(string model, IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("model", model);
        writer.WriteStartArray("messages");
        foreach (var message in messages)
        {
            WriteTextMessage(writer, message.Role, message.Content);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>线上整理只发一对 system/user 时用这个重载。</summary>
    public static byte[] WriteOnline(string model, string system, string user) =>
        WriteOnline(model, [new ChatMessage("system", system), new ChatMessage("user", user)]);

    public static LlamaChatParsed Read(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, isFinalBlock: true, state: default);
        string? text = null;
        var logprobs = new List<double>();
        var logprobsDepth = -1;
        var tokenArrayDepth = -1;
        var tokenDepth = -1;
        var captureLogprob = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("content"))
                {
                    if (!reader.Read())
                    {
                        break;
                    }

                    if (reader.TokenType == JsonTokenType.String && text is null)
                    {
                        text = reader.GetString();
                    }
                    else if (reader.TokenType == JsonTokenType.StartArray && logprobsDepth >= 0 && tokenArrayDepth < 0)
                    {
                        tokenArrayDepth = reader.CurrentDepth;
                    }

                    continue;
                }

                if (reader.ValueTextEquals("logprobs"))
                {
                    if (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
                    {
                        logprobsDepth = reader.CurrentDepth;
                    }

                    continue;
                }

                if (captureLogprob && reader.ValueTextEquals("logprob") && reader.CurrentDepth == tokenDepth + 1)
                {
                    if (reader.Read() && reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value))
                    {
                        logprobs.Add(value);
                    }

                    captureLogprob = false;
                }

                continue;
            }

            if (reader.TokenType == JsonTokenType.StartObject)
            {
                if (tokenArrayDepth >= 0 && tokenDepth < 0 && reader.CurrentDepth == tokenArrayDepth + 1)
                {
                    tokenDepth = reader.CurrentDepth;
                    captureLogprob = true;
                }

                continue;
            }

            if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == tokenDepth)
            {
                tokenDepth = -1;
                captureLogprob = false;
                continue;
            }

            if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == tokenArrayDepth)
            {
                tokenArrayDepth = -1;
            }

            if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == logprobsDepth)
            {
                logprobsDepth = -1;
                tokenArrayDepth = -1;
                tokenDepth = -1;
                captureLogprob = false;
            }
        }

        return new LlamaChatParsed(text, logprobs);
    }

    private static void WriteCommon(Utf8JsonWriter writer, IReadOnlyList<LoraScale> loras, int? maxTokens)
    {
        writer.WriteNumber("temperature", 0);
        writer.WriteBoolean("logprobs", true);
        writer.WriteNumber("top_logprobs", 1);
        if (maxTokens is int limit)
        {
            writer.WriteNumber("max_tokens", limit);
        }

        if (loras.Count == 0)
        {
            return;
        }

        writer.WriteStartArray("lora");
        foreach (var lora in loras)
        {
            writer.WriteStartObject();
            writer.WriteNumber("id", lora.Id);
            writer.WriteNumber("scale", lora.Scale);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteTextMessage(Utf8JsonWriter writer, string role, string content)
    {
        writer.WriteStartObject();
        writer.WriteString("role", role);
        writer.WriteString("content", content);
        writer.WriteEndObject();
    }

    private static void WriteAudioMessage(Utf8JsonWriter writer, string wavBase64)
    {
        writer.WriteStartObject();
        writer.WriteString("role", "user");
        writer.WriteStartArray("content");
        writer.WriteStartObject();
        writer.WriteString("type", "input_audio");
        writer.WriteStartObject("input_audio");
        writer.WriteString("data", wavBase64);
        writer.WriteString("format", "wav");
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}

/// <summary>响应里的正文和 token logprob。logprob 只取每个 token 自身的值，不含 top_logprobs。</summary>
internal readonly record struct LlamaChatParsed(string? Text, IReadOnlyList<double> Logprobs);
