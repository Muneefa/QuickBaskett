namespace QuickBasket.Application.Common;

public sealed class AssistantUnavailableException(string message) : Exception(message);
