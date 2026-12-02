using System.Text.Json;

namespace QuickBasket.Application.Abstractions.Services;

public sealed record LlmRequest(string SystemPrompt, IReadOnlyList<LlmMessage> Messages, IReadOnlyList<LlmToolDefinition> Tools);

public sealed record LlmMessage(string Role, string? Text = null, IReadOnlyList<LlmContentBlock>? Blocks = null);

public sealed record LlmContentBlock(
    string Type,
    string? Text = null,
    string? Id = null,
    string? Name = null,
    JsonElement? Input = null,
    string? ToolUseId = null);

public sealed record LlmToolDefinition(string Name, string Description, JsonElement InputSchema);

public sealed record LlmToolCall(string Id, string Name, JsonElement Arguments);

public sealed record LlmResponse(string? Text, IReadOnlyList<LlmToolCall> ToolCalls);

public interface ILlmClient
{
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}
