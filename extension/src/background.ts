// Service worker: conecta ao NativeHost, guarda as últimas regras válidas, mantém as regras DNR em
// dia, expira sessões mesmo desconectado e trata abas já abertas e navegação SPA.
import { getStateRequest, helloRequest, NativeHostName, parseHostMessage } from "./protocol.js";
import { blockingSessions, compile, isActive, toRegex } from "./rules.js";
import { blockPageUrl, isBlockPage, loadState, saveState } from "./store.js";

const ExpiryAlarm = "focusguard-expiry";
const ReconnectAlarm = "focusguard-reconnect";
const MinReconnectDelayMs = 2_000;
const MaxReconnectDelayMs = 60_000;

let port: chrome.runtime.Port | null = null;
let reconnectDelayMs = MinReconnectDelayMs;
let reconnectTimer: ReturnType<typeof setTimeout> | undefined;
let applying: Promise<void> = Promise.resolve();

// ---------- Conexão com o NativeHost ----------

function connect(): void {
  if (port !== null) {
    return;
  }

  clearTimeout(reconnectTimer);
  try {
    port = chrome.runtime.connectNative(NativeHostName);
  } catch (error) {
    port = null;
    void saveState({ hostAvailable: false, engineConnected: false, lastError: String(error) });
    scheduleReconnect();
    return;
  }

  port.onMessage.addListener((message: unknown) => void onHostMessage(message));
  port.onDisconnect.addListener(() => {
    const reason = chrome.runtime.lastError?.message ?? "Conexão encerrada.";
    port = null;
    // As regras atuais continuam valendo; sessões expiram pelo alarme.
    void saveState({ hostAvailable: false, engineConnected: false, lastError: reason });
    scheduleReconnect();
  });

  port.postMessage(helloRequest(chrome.runtime.getManifest().version));
  port.postMessage(getStateRequest());
}

function scheduleReconnect(): void {
  clearTimeout(reconnectTimer);
  reconnectTimer = setTimeout(connect, reconnectDelayMs);
  reconnectDelayMs = Math.min(reconnectDelayMs * 2, MaxReconnectDelayMs);
}

async function onHostMessage(raw: unknown): Promise<void> {
  const message = parseHostMessage(raw);
  if (message === null) {
    console.warn("FocusGuard: mensagem inválida do host ignorada.");
    return;
  }

  reconnectDelayMs = MinReconnectDelayMs;
  switch (message.type) {
    case "hello":
      await saveState({ hostAvailable: true, lastError: null });
      break;

    case "status":
      await saveState({ hostAvailable: true, engineConnected: message.connected, lastError: message.connected ? null : message.message });
      if (message.connected) {
        port?.postMessage(getStateRequest());
      }

      break;

    case "state":
      await saveState({ sessions: message.sessions, receivedAtUtc: message.generatedAtUtc, hostAvailable: true, engineConnected: true, lastError: null });
      await applyRules();
      break;

    case "error":
      console.warn(`FocusGuard: erro do host (${message.code}): ${message.message}`);
      await saveState({ lastError: message.message });
      break;
  }
}

// ---------- Aplicação das regras ----------

/** Serializa aplicações para que atualizações DNR nunca se sobreponham. */
function applyRules(): Promise<void> {
  applying = applying.then(applyRulesNow, applyRulesNow);
  return applying;
}

async function applyRulesNow(): Promise<void> {
  const state = await loadState();
  const now = Date.now();
  const active = state.sessions.filter((s) => isActive(s, now));
  const { rules, truncated } = compile(active, now);

  // Substituição atômica: remove todas as regras antigas e adiciona as novas na mesma chamada.
  // IDs estáveis: a compilação é determinística (padrões ordenados), então o mesmo estado gera os
  // mesmos IDs.
  const existing = await chrome.declarativeNetRequest.getDynamicRules();
  const blockPage = chrome.runtime.getURL("blocked.html");
  await chrome.declarativeNetRequest.updateDynamicRules({
    removeRuleIds: existing.map((r) => r.id),
    addRules: rules.map((rule, index) => ({
      id: index + 1,
      priority: rule.priority,
      action:
        rule.decision === "block"
          ? { type: "redirect", redirect: { regexSubstitution: `${blockPage}#\\0` } }
          : { type: "allow" },
      condition: {
        regexFilter: toRegex(rule.pattern),
        isUrlFilterCaseSensitive: false,
        resourceTypes: ["main_frame"],
      },
    })),
  });

  if (truncated !== state.truncated) {
    await saveState({ truncated });
  }

  await scheduleExpiry(active);
  await updateBadge(active.length);
  await checkOpenTabs();
}

/** Alarme no próximo fim de sessão: libera os sites mesmo sem conexão com o FocusGuard. */
async function scheduleExpiry(active: readonly { endsAtUtc: string }[]): Promise<void> {
  await chrome.alarms.clear(ExpiryAlarm);
  if (active.length > 0) {
    const next = Math.min(...active.map((s) => Date.parse(s.endsAtUtc)));
    await chrome.alarms.create(ExpiryAlarm, { when: next + 500 });
  }
}

async function updateBadge(activeCount: number): Promise<void> {
  await chrome.action.setBadgeBackgroundColor({ color: "#B91C1C" });
  await chrome.action.setBadgeText({ text: activeCount > 0 ? "ON" : "" });
}

// ---------- Abas abertas e navegação SPA ----------

async function enforceOnTab(tabId: number, url: string | undefined): Promise<void> {
  if (url === undefined || isBlockPage(url)) {
    return;
  }

  const state = await loadState();
  if (blockingSessions(url, state.sessions, Date.now()).length > 0) {
    await chrome.tabs.update(tabId, { url: blockPageUrl(url) });
  }
}

/** Ao iniciar uma sessão, abas que já estavam no site bloqueado também são redirecionadas. */
async function checkOpenTabs(): Promise<void> {
  const tabs = await chrome.tabs.query({ url: ["http://*/*", "https://*/*"] });
  await Promise.all(tabs.map((tab) => (tab.id === undefined ? Promise.resolve() : enforceOnTab(tab.id, tab.url))));
}

// YouTube Shorts e outros SPAs trocam a URL com history.pushState, sem nova requisição de documento:
// o DNR não vê essa navegação, então ela é verificada aqui.
chrome.webNavigation.onHistoryStateUpdated.addListener((details) => {
  if (details.frameId === 0) {
    void enforceOnTab(details.tabId, details.url);
  }
});

chrome.webNavigation.onReferenceFragmentUpdated.addListener((details) => {
  if (details.frameId === 0) {
    void enforceOnTab(details.tabId, details.url);
  }
});

// Rede de segurança: se uma navegação passar antes das regras DNR serem atualizadas.
chrome.webNavigation.onCommitted.addListener((details) => {
  if (details.frameId === 0) {
    void enforceOnTab(details.tabId, details.url);
  }
});

// ---------- Ciclo de vida ----------

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === ExpiryAlarm) {
    void applyRules();
  } else if (alarm.name === ReconnectAlarm) {
    connect();
  }
});

chrome.runtime.onMessage.addListener((message: unknown, _sender, sendResponse) => {
  // A página de bloqueio e o popup só pedem para reconectar; nenhum comando altera regras.
  if (typeof message === "object" && message !== null && (message as { type?: unknown }).type === "reconnect") {
    reconnectDelayMs = MinReconnectDelayMs;
    connect();
    port?.postMessage(getStateRequest());
    sendResponse({ ok: true });
  }

  return false;
});

// Cada vez que o service worker acorda: reaplica as últimas regras válidas (descartando as
// expiradas) e reconecta. O alarme periódico cobre o caso de o worker ser suspenso sem conexão.
void chrome.alarms.create(ReconnectAlarm, { periodInMinutes: 1 });
void applyRules();
connect();
