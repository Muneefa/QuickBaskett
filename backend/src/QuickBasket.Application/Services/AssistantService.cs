using System.Text.Json;
using Microsoft.Extensions.Logging;
using QuickBasket.Application.Abstractions.Services;
using QuickBasket.Application.Common;
using QuickBasket.Application.DTOs;

namespace QuickBasket.Application.Services;

public sealed class AssistantService(
    ILlmClient llm,
    IAssistantToolExecutor tools,
    ILogger<AssistantService> logger) : IAssistantService
{
    private const int MaxToolRounds = 5;
    private const string MaxRoundsReply = "I couldn't finish that request just now. Please try again or contact QuickBasket support.";

    public async Task<AssistantChatResponse> ChatAsync(Guid userId, ChatRequest request, CancellationToken ct = default)
    {
        if (userId == Guid.Empty) throw new UnauthorizedAppException("A signed-in customer is required.");
        if (request.Messages is null || request.Messages.Count is < 1 or > 20)
            throw new ValidationException("Send between 1 and 20 messages.");

        var messages = new List<LlmMessage>(request.Messages.Count + MaxToolRounds * 2);
        foreach (var message in request.Messages)
        {
            if (message.Role is not ("user" or "assistant")) throw new ValidationException("Message role must be user or assistant.");
            if (string.IsNullOrWhiteSpace(message.Text) || message.Text.Length > 1000)
                throw new ValidationException("Each message must contain 1 to 1000 characters.");
            messages.Add(new LlmMessage(message.Role, message.Text));
        }

        var suggested = new Dictionary<Guid, ProductDto>();
        for (var round = 0; round < MaxToolRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            var response = await llm.CompleteAsync(new LlmRequest(AssistantPrompts.System, messages, tools.Definitions), ct);
            if (response.ToolCalls.Count == 0)
                return new AssistantChatResponse(NonEmptyReply(response.Text), suggested.Values.Take(8).ToList());

            var assistantBlocks = response.ToolCalls.Select(call => new LlmContentBlock(
                "tool_use", Id: call.Id, Name: call.Name, Input: call.Arguments)).ToList();
            messages.Add(new LlmMessage("assistant", response.Text, assistantBlocks));

            var resultBlocks = new List<LlmContentBlock>(response.ToolCalls.Count);
            foreach (var call in response.ToolCalls)
            {
                if (string.IsNullOrWhiteSpace(call.Id)) throw new ValidationException("Tool call is missing its identifier.");
                var result = await tools.ExecuteAsync(userId, call.Name, call.Arguments, ct);
                if (result.Products is not null)
                    foreach (var product in result.Products) suggested.TryAdd(product.Id, product);
                resultBlocks.Add(new LlmContentBlock("tool_result", Text: result.Content, ToolUseId: call.Id));
            }
            messages.Add(new LlmMessage("user", Blocks: resultBlocks));
        }

        logger.LogWarning("Assistant stopped after reaching the {ToolRounds} tool-round limit", MaxToolRounds);
        return new AssistantChatResponse(MaxRoundsReply, suggested.Values.Take(8).ToList());
    }

    private static string NonEmptyReply(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "I'm sorry, I couldn't prepare a reply. Please try again." : text.Trim();
}
