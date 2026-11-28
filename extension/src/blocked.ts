// Página de bloqueio: mostra o site, o perfil, o tipo de sessão e o tempo restante. Quando a sessão
// termina (ou deixa de bloquear este endereço), volta sozinha para o endereço original.
import { blockingSessions } from "./rules.js";
import { formatRemaining, formatTime, loadState, onStateChanged, type StoredState } from "./store.js";

const originalUrl = decodeURIComponentSafe(location.hash.slice(1));
const element = <T extends HTMLElement>(id: string): T => document.getElementById(id) as T;

let state: StoredState | null = null;

function decodeURIComponentSafe(text: string): string {
  // O fragmento vem da substituição do DNR (URL crua) ou de blockPageUrl (também crua).
  try {
    return text.includes("%") && !/^https?:/.test(text) ? decodeURIComponent(text) : text;
  } catch {
    return text;
  }
}

function hostOf(url: string): string {
  try {
    return new URL(url).hostname;
  } catch {
    return url;
  }
}

function render(): void {
  if (state === null) {
    return;
  }

  const sessions = blockingSessions(originalUrl, state.sessions, Date.now());
  if (sessions.length === 0) {
    element("title").textContent = "Site liberado";
    element("reason").textContent = "A sessão de foco terminou. Abrindo o site…";
    element("details").hidden = true;
    if (/^https?:\/\//.test(originalUrl)) {
      location.replace(originalUrl);
    }

    return;
  }

  const longest = sessions[0]!;
  const ends = Date.parse(longest.endsAtUtc);
  const profiles = [...new Set(sessions.map((s) => s.profileName))].join(", ");

  element("title").textContent = "Este site está bloqueado";
  element("site").textContent = hostOf(originalUrl);
  element("reason").textContent = sessions.some((s) => s.isScheduled)
    ? "Bloqueado por uma rotina de foco do FocusGuard."
    : "Bloqueado por uma sessão de foco do FocusGuard.";
  element("profile").textContent = profiles;
  element("until").textContent = formatTime(longest.endsAtUtc);
  element("remaining").textContent = formatRemaining(ends - Date.now());
  element("details").hidden = false;
  element("offline").hidden = state.engineConnected;
}

document.title = "Bloqueado pelo FocusGuard";
element("url").textContent = originalUrl;
element("back").addEventListener("click", () => {
  if (history.length > 1) {
    history.back();
  } else {
    window.close();
  }
});

onStateChanged((next) => {
  state = next;
  render();
});

void loadState().then((loaded) => {
  state = loaded;
  render();
  setInterval(render, 1000);
});
