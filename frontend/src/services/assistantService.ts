import { api } from "./apiClient";
import type { Product } from "@/types/catalog";

export interface AssistantHistoryMessage {
  role: "user" | "assistant";
  text: string;
}

export interface AssistantChatRequest {
  messages: AssistantHistoryMessage[];
}

export interface AssistantChatResponse {
  reply: string;
  products: Product[];
}

export const assistantService = {
  chat: (request: AssistantChatRequest) =>
    api<AssistantChatResponse>("/api/assistant/chat", { method: "POST", body: request }),
};
