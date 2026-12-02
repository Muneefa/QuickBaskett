import { useRef, useState, useEffect } from "react";
import { Link } from "react-router-dom";
import { Drawer } from "@/components/ui/Drawer";
import { ChatBubble } from "./ChatBubble";
import { ShoppingListCard } from "./ShoppingListCard";
import { SuggestedPrompts } from "./SuggestedPrompts";
import { ProductCard } from "@/components/product/ProductCard";
import { Button } from "@/components/ui/Button";
import { useAssistant } from "@/contexts/AssistantContext";
import { useCart } from "@/hooks/useCart";
import { useAuth } from "@/hooks/useAuth";
import { useToast } from "@/contexts/ToastContext";
import { ApiError } from "@/services/apiClient";
import { assistantService } from "@/services/assistantService";
import { paths } from "@/routes/routePaths";
import { PROMPTS, suggest } from "@/utils/assistantLogic";
import type { Product } from "@/types/catalog";
import type { ChatMessage } from "@/types/assistant";

type PanelMessage = ChatMessage & { products?: Product[] };
const hello: PanelMessage = { id: 0, role: "bot", text: "Hi! Tell me what you're planning and I'll suggest items. I can help with orders, but you choose and pay yourself." };

export function AssistantPanel({ products }: { products: Product[] }) {
  const { open, setOpen } = useAssistant();
  const { add } = useCart();
  const { user } = useAuth();
  const toast = useToast();
  const [msgs, setMsgs] = useState<PanelMessage[]>([hello]);
  const [text, setText] = useState("");
  const [sending, setSending] = useState(false);
  const end = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const returnFocus = useRef<HTMLElement | null>(null);
  const wasOpen = useRef(false);
  const nextId = useRef(1);

  useEffect(() => {
    if (open && !wasOpen.current) {
      returnFocus.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
      wasOpen.current = true;
      input.current?.focus();
    } else if (!open && wasOpen.current) {
      wasOpen.current = false;
      returnFocus.current?.focus();
    }
  }, [open]);
  useEffect(() => { end.current?.scrollIntoView({ block: "end" }); }, [msgs, open, sending]);

  const send = async (value: string) => {
    const message = value.trim();
    if (!message || sending || user?.role !== "Customer") return;

    const history = msgs.filter(m => m.id !== 0).map(m => ({
      role: m.role === "me" ? "user" as const : "assistant" as const,
      text: m.text.slice(-1000),
    }));
    setMsgs(current => [...current, { id: nextId.current++, role: "me", text: message }]);
    setText("");
    setSending(true);
    try {
      const response = await assistantService.chat({
        messages: [...history.slice(-19), { role: "user", text: message }],
      });
      const reply = response.reply || response.message || response.response || "Here are a few items that may help.";
      const suggestions = response.products ?? response.recommendedProducts ?? [];
      setMsgs(current => [...current, { id: nextId.current++, role: "bot", text: reply, products: suggestions }]);
    } catch (error) {
      if (error instanceof ApiError && error.status === 0) {
        const list = suggest(message, products);
        setMsgs(current => [...current, list
          ? { id: nextId.current++, role: "bot", text: "I'm offline right now, so here's a local suggestion to get you started.", list }
          : { id: nextId.current++, role: "bot", text: "I can't reach the assistant right now. Please try again shortly." }]);
      } else {
        const friendly = error instanceof ApiError && error.status === 429
          ? "You've sent too many messages. Please wait a moment and try again."
          : error instanceof ApiError && error.status >= 500
            ? "The assistant is temporarily unavailable. Please try again shortly."
            : error instanceof ApiError && error.status === 401
              ? "Please sign in again to chat with the assistant."
              : "I couldn't send that message. Please try again.";
        setMsgs(current => [...current, { id: nextId.current++, role: "bot", text: friendly }]);
      }
    } finally {
      setSending(false);
    }
  };

  const toggle = (msgId: number, pid: string) => setMsgs(current => current.map(m => m.id === msgId && m.list
    ? { ...m, list: { ...m.list, items: m.list.items.map(i => i.productId === pid ? { ...i, on: !i.on } : i) } } : m));
  const addAll = async (msgId: number) => {
    const msg = msgs.find(m => m.id === msgId);
    if (user?.role !== "Customer" || !msg?.list) return;
    for (const item of msg.list.items.filter(item => item.on)) await add(item.productId, item.qty);
    setMsgs(current => current.map(m => m.id === msgId && m.list ? { ...m, list: { ...m.list, added: true } } : m));
    toast.push("List added to your cart");
  };

  return (
    <Drawer open={open} title="Shopping assistant" onClose={() => setOpen(false)}>
      {user?.role !== "Customer" ? (
        <div className="space-y-3 p-5">
          <p className="text-sm">Sign in as a customer to chat with the shopping assistant.</p>
          <Link to={paths.login} onClick={() => setOpen(false)} className="inline-flex min-h-11 items-center rounded-xl bg-brand px-4 py-2 text-sm font-bold text-brand-ink">Sign in to chat</Link>
          <p className="text-xs text-muted">Assistant can suggest items and check orders. It can't take payments.</p>
        </div>
      ) : (
        <div className="flex h-full flex-col">
          <div className="flex-1 space-y-2 overflow-auto p-3" role="log" aria-label="Assistant conversation" aria-live="polite" aria-relevant="additions text" aria-busy={sending}>
            {msgs.map(m => (
              <ChatBubble key={m.id} me={m.role === "me"}>
                <span className="sr-only">{m.role === "me" ? "You: " : "Assistant: "}</span>{m.text}
                {m.list && <ShoppingListCard list={m.list} products={products} onToggle={pid => toggle(m.id, pid)} onAdd={() => void addAll(m.id)} />}
                {m.products && m.products.length > 0 && (
                  <div className="mt-2 grid grid-cols-2 gap-2" role="group" aria-label="Suggested products">
                    {m.products.map(product => <ProductCard key={product.id} product={product} />)}
                  </div>
                )}
              </ChatBubble>
            ))}
            {sending && <div role="status" aria-label="Assistant is typing" className="w-fit rounded-2xl bg-surface2 px-3 py-2 text-sm text-muted">Assistant is typing…</div>}
            <div ref={end} />
          </div>
          <SuggestedPrompts prompts={PROMPTS} onPick={value => void send(value)} />
          <p id="assistant-note" className="px-3 pb-2 text-xs text-muted">Assistant can suggest items and check orders. It can't take payments.</p>
          <form onSubmit={event => { event.preventDefault(); void send(text); }} className="flex gap-2 border-t border-line p-3">
            <input ref={input} value={text} onChange={event => setText(event.target.value)} placeholder="What are you shopping for?" aria-label="Message the shopping assistant" aria-describedby="assistant-note" maxLength={1000} disabled={sending}
              className="h-11 flex-1 rounded-xl border border-line bg-surface2 px-3 text-sm disabled:opacity-60" />
            <Button type="submit" disabled={sending || !text.trim()} aria-label="Send message">{sending ? "Sending…" : "Send"}</Button>
          </form>
        </div>
      )}
    </Drawer>
  );
}
