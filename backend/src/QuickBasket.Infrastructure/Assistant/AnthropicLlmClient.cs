using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using QuickBasket.Application.Abstractions.Services;
using QuickBasket.Application.Common;

namespace QuickBasket.Infrastructure.Assistant;

public sealed class AnthropicLlmClient(HttpClient httpClient, IOptions<AnthropicOptions> options) : ILlmClient
{
    private static readonly Uri MessagesEndpoint = new("https://api.anthropic.com/v1/messages");
    private readonly AnthropicOptions _options = options.Value;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var payload = new
        {
            model = _options.Model,
            max_tokens = _options.MaxTokens,
            system = request.SystemPrompt,
            messages = request.Messages.Select(ToProviderMessage).ToArray(),
            tools = request.Tools.Select(t => new { name = t.Name, description = t.Description, input_schema = t.InputSchema }).ToArray()
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, MessagesEndpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        message.Headers.TryAddWithoutValidation("x-api-key", _options.ApiKey);
        message.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AssistantUnavailableException("The assistant is taking too long to respond. Please try again.");
        }
        catch (HttpRequestException)
        {
            throw new AssistantUnavailableException("The assistant is temporarily unavailable. Please try again shortly.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var detail = response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500
                    ? "The assistant is busy. Please try again in a moment."
                    : "The assistant provider is not available.";
                throw new AssistantUnavailableException(detail);
            }

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                return ParseResponse(document.RootElement);
            }
            catch (JsonException)
            {
                throw new AssistantUnavailableException("The assistant returned an invalid response. Please try again.");
            }
        }
    }

    private static object ToProviderMessage(LlmMessage message)
    {
        if (message.Blocks is null) return new { role = message.Role, content = message.Text ?? string.Empty };
        var content = message.Blocks.Select(block => block.Type switch
        {
            "tool_use" => (object)new { type = block.Type, id = block.Id, name = block.Name, input = block.Input },
            "tool_result" => new { type = block.Type, tool_use_id = block.ToolUseId, content = block.Text ?? string.Empty },
            _ => new { type = "text", text = block.Text ?? string.Empty }
        }).ToArray();
        return new { role = message.Role, content };
    }

    private static LlmResponse ParseResponse(JsonElement root)
    {
        if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            throw new AssistantUnavailableException("The assistant returned an invalid response. Please try again.");

        var texts = new List<string>();
        var calls = new List<LlmToolCall>();
        foreach (var block in content.EnumerateArray())
        {
            if (!block.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) continue;
            if (type.GetString() == "text" && block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                texts.Add(text.GetString() ?? string.Empty);
            else if (type.GetString() == "tool_use")
            {
                var id = RequiredString(block, "id");
                var name = RequiredString(block, "name");
                if (!block.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object)
                    throw new AssistantUnavailableException("The assistant returned an invalid tool call.");
                calls.Add(new LlmToolCall(id, name, input.Clone()));
            }
        }
        return new LlmResponse(string.Join("\n", texts), calls);
    }

    private static string RequiredString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw new AssistantUnavailableException("The assistant returned an invalid tool call.");
}
