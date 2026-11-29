// Popup: estado da conexão com o FocusGuard e sessões que bloqueiam sites agora. Só leitura.
import { isActive } from "./rules.js";
import { formatRemaining, formatTime, loadState, onStateChanged, type StoredState } from "./store.js";

const element = <T extends HTMLElement>(id: string): T => document.getElementById(id) as T;

function render(state: StoredState): void {
  const status = element("status");
  if (state.engineConnected) {
    status.textContent = "Conectado ao FocusGuard";
    status.className = "status ok";
  } else if (state.hostAvailable) {
    status.textContent = "Serviço FocusGuard sem conexão — mantendo as últimas regras";
    status.className = "status warn";
  } else {
    status.textContent = "Sem comunicação com o FocusGuard";
    status.className = "status error";
  }

  element("error").textContent = state.engineConnected ? "" : (state.lastError ?? "");
  element("truncated").hidden = !state.truncated;

  const list = element("sessions");
  list.replaceChildren();
  const now = Date.now();
  const active = state.sessions.filter((s) => isActive(s, now));
  for (const session of active) {
    const blocks = session.rules.filter((r) => !r.isException).length;
    const exceptions = session.rules.length - blocks;
    const item = document.createElement("li");
    const title = document.createElement("strong");
    title.textContent = session.profileName + (session.isScheduled ? " (rotina)" : "");
    const detail = document.createElement("span");
    detail.textContent =
      `até ${formatTime(session.endsAtUtc)} (${formatRemaining(Date.parse(session.endsAtUtc) - now)}) · ` +
      `${blocks} site(s)` + (exceptions > 0 ? `, ${exceptions} exceção(ões)` : "");
    item.append(title, detail);
    list.append(item);
  }

  element("empty").hidden = active.length > 0;
}

element("reconnect").addEventListener("click", () => {
  void chrome.runtime.sendMessage({ type: "reconnect" });
});

onStateChanged(render);
void loadState().then((state) => {
  render(state);
  setInterval(() => void loadState().then(render), 1000);
});
