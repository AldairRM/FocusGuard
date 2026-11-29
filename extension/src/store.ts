// Estado persistido em chrome.storage.local: as últimas regras válidas e o estado da conexão.
// Nada de histórico de navegação é guardado.
import type { WebSession } from "./rules.js";

export interface StoredState {
  /** Sessões do último estado válido recebido (as expiradas são ignoradas na aplicação). */
  readonly sessions: WebSession[];
  readonly receivedAtUtc: string | null;
  /** O NativeHost respondeu (o registro do host e a extensão estão corretos). */
  readonly hostAvailable: boolean;
  /** O motor (serviço FocusGuard) está em execução e conectado ao host. */
  readonly engineConnected: boolean;
  readonly lastError: string | null;
  /** O limite de regras do navegador foi atingido. */
  readonly truncated: boolean;
}

const StorageKey = "focusguard";

const Empty: StoredState = {
  sessions: [],
  receivedAtUtc: null,
  hostAvailable: false,
  engineConnected: false,
  lastError: null,
  truncated: false,
};

export async function loadState(): Promise<StoredState> {
  const stored = (await chrome.storage.local.get(StorageKey))[StorageKey] as Partial<StoredState> | undefined;
  return { ...Empty, ...stored };
}

export async function saveState(patch: Partial<StoredState>): Promise<StoredState> {
  const next = { ...(await loadState()), ...patch };
  await chrome.storage.local.set({ [StorageKey]: next });
  return next;
}

export function onStateChanged(listener: (state: StoredState) => void): void {
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && changes[StorageKey]) {
      listener({ ...Empty, ...(changes[StorageKey].newValue as Partial<StoredState>) });
    }
  });
}

/** Página de bloqueio com a URL original no fragmento (não é enviada a nenhum servidor). */
export function blockPageUrl(originalUrl: string): string {
  return `${chrome.runtime.getURL("blocked.html")}#${originalUrl}`;
}

export function isBlockPage(url: string | undefined): boolean {
  return url !== undefined && url.startsWith(chrome.runtime.getURL("blocked.html"));
}

export function formatTime(iso: string): string {
  return new Date(iso).toLocaleTimeString("pt-BR", { hour: "2-digit", minute: "2-digit" });
}

export function formatRemaining(ms: number): string {
  const total = Math.max(0, Math.ceil(ms / 1000));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const seconds = total % 60;
  const two = (n: number): string => n.toString().padStart(2, "0");
  return hours > 0 ? `${hours}:${two(minutes)}:${two(seconds)}` : `${two(minutes)}:${two(seconds)}`;
}
