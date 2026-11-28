// Correspondência de sites, precedência entre perfis e compilação para regras declarativeNetRequest.
// Módulo puro (sem APIs do navegador) para ser testado no Node.
//
// Semântica (igual ao FocusGuard.Domain.Websites.WebsiteRule):
// - host: igual ao da regra (ignorando "www.") ou, com includeSubdomains, subdomínio dele;
//   "youtube.com" nunca corresponde a "notyoutube.com".
// - caminho: prefixo por segmento, sem distinção de maiúsculas ("/shorts" ≠ "/shortsx").
// - URL bloqueada se ALGUMA sessão ativa tem bloqueio que corresponde e NENHUMA exceção da MESMA
//   sessão corresponde: exceção de um perfil não anula bloqueio de outro.

export interface SiteRule {
  readonly id: string;
  readonly host: string;
  readonly includeSubdomains: boolean;
  readonly path: string;
  readonly isException: boolean;
}

export interface WebSession {
  readonly sessionId: string;
  readonly profileName: string;
  readonly endsAtUtc: string;
  readonly isScheduled: boolean;
  readonly rules: readonly SiteRule[];
}

export interface Pattern {
  readonly host: string;
  readonly includeSubdomains: boolean;
  readonly path: string;
}

export interface UrlParts {
  readonly host: string;
  readonly path: string;
}

/** Limite conservador (o navegador aceita 5.000 regras dinâmicas "inseguras" e 1.000 regex). */
export const MaxDnrRules = 1000;

/** Só http(s). Host em minúsculas sem "www." e sem ponto final; caminho em minúsculas. */
export function parseUrl(url: string): UrlParts | null {
  let parsed: URL;
  try {
    parsed = new URL(url);
  } catch {
    return null;
  }

  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") {
    return null;
  }

  let host = parsed.hostname.toLowerCase().replace(/\.$/, "");
  if (host.startsWith("www.") && host.length > 4) {
    host = host.slice(4);
  }

  return { host, path: parsed.pathname.toLowerCase() };
}

function hostMatches(pattern: Pattern, host: string): boolean {
  return host === pattern.host || (pattern.includeSubdomains && host.endsWith("." + pattern.host));
}

/** <paramref name="prefix"/> é prefixo por segmento de <paramref name="path"/> ("" é prefixo de tudo). */
function isPathPrefix(prefix: string, path: string): boolean {
  return prefix === "" || path === prefix || path.startsWith(prefix + "/");
}

export function matches(pattern: Pattern, url: UrlParts): boolean {
  return hostMatches(pattern, url.host) && isPathPrefix(pattern.path, url.path);
}

export function isActive(session: WebSession, now: number): boolean {
  const end = Date.parse(session.endsAtUtc);
  return Number.isFinite(end) && end > now;
}

/** Sessões ativas que bloqueiam a URL (vazio = liberada), ordenadas pelo fim mais distante. */
export function blockingSessions(url: string, sessions: readonly WebSession[], now: number): WebSession[] {
  const parts = parseUrl(url);
  if (parts === null) {
    return [];
  }

  return sessions
    .filter((s) => isActive(s, now))
    .filter(
      (s) =>
        s.rules.some((r) => !r.isException && matches(r, parts)) &&
        !s.rules.some((r) => r.isException && matches(r, parts)),
    )
    .sort((a, b) => Date.parse(b.endsAtUtc) - Date.parse(a.endsAtUtc));
}

// ---------- Compilação para DNR ----------

/** Interseção de dois padrões (também é um padrão) ou null se disjuntos. */
export function intersect(a: Pattern, b: Pattern): Pattern | null {
  let host: string;
  let includeSubdomains: boolean;
  if (a.host === b.host) {
    host = a.host;
    includeSubdomains = a.includeSubdomains && b.includeSubdomains;
  } else if (a.includeSubdomains && b.host.endsWith("." + a.host)) {
    host = b.host;
    includeSubdomains = b.includeSubdomains;
  } else if (b.includeSubdomains && a.host.endsWith("." + b.host)) {
    host = a.host;
    includeSubdomains = a.includeSubdomains;
  } else {
    return null;
  }

  let path: string;
  if (isPathPrefix(a.path, b.path)) {
    path = b.path;
  } else if (isPathPrefix(b.path, a.path)) {
    path = a.path;
  } else {
    return null;
  }

  return { host, includeSubdomains, path };
}

function key(p: Pattern): string {
  return `${p.includeSubdomains ? "*." : ""}${p.host}${p.path}`;
}

/** <paramref name="inner"/> ⊆ <paramref name="outer"/>. */
function within(inner: Pattern, outer: Pattern): boolean {
  const i = intersect(inner, outer);
  return i !== null && key(i) === key(inner);
}

/**
 * Especificidade: se c ⊂ r (estritamente), specificity(c) > specificity(r). Vira a prioridade DNR,
 * para que vença sempre o padrão mais específico que corresponde à URL.
 */
export function specificity(p: Pattern): number {
  const labels = p.host.split(".").length;
  const segments = p.path === "" ? 0 : p.path.split("/").length - 1;
  return (labels * 2 + (p.includeSubdomains ? 0 : 1)) * 1000 + segments;
}

function escapeRegex(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

/** Regex RE2 que corresponde à URL inteira (para usar \0 na substituição). */
export function toRegex(p: Pattern): string {
  const host = (p.includeSubdomains ? "([^/?#@:]+\\.)?" : "(www\\.)?") + escapeRegex(p.host);
  return `^https?://${host}\\.?(:[0-9]+)?${escapeRegex(p.path)}([/?#].*)?$`;
}

export type Decision = "block" | "allow";

export interface CompiledRule {
  readonly pattern: Pattern;
  readonly decision: Decision;
  readonly priority: number;
}

export interface CompileResult {
  readonly rules: CompiledRule[];
  /** Verdadeiro se o limite de regras foi atingido (algumas combinações ficaram de fora). */
  readonly truncated: boolean;
}

/**
 * Compila as sessões ativas em regras com prioridade = especificidade. O conjunto de padrões é
 * fechado por interseção: para qualquer URL, o padrão mais específico do conjunto que corresponde a
 * ela determina exatamente quais regras originais correspondem, e a decisão daquele padrão é a
 * decisão correta. Assim, exceções valem só dentro do próprio perfil, mesmo com regras "allow"
 * (que no DNR valeriam para todos).
 */
export function compile(sessions: readonly WebSession[], now: number, maxRules = MaxDnrRules): CompileResult {
  const active = sessions.filter((s) => isActive(s, now) && s.rules.length > 0);
  const blocks = active.flatMap((s) => s.rules.filter((r) => !r.isException));
  if (blocks.length === 0) {
    return { rules: [], truncated: false };
  }

  const closure = new Map<string, Pattern>();
  const add = (p: Pattern): void => {
    const normalized = { host: p.host, includeSubdomains: p.includeSubdomains, path: p.path };
    closure.set(key(normalized), normalized);
  };
  for (const session of active) {
    session.rules.forEach(add);
  }

  // Fecho por interseção (limitado para não estourar a cota do navegador).
  let truncated = false;
  let frontier = [...closure.values()];
  while (frontier.length > 0 && !truncated) {
    const next: Pattern[] = [];
    const all = [...closure.values()];
    for (const a of frontier) {
      for (const b of all) {
        const i = intersect(a, b);
        if (i !== null && !closure.has(key(i))) {
          if (closure.size >= maxRules * 4) {
            truncated = true;
            break;
          }

          closure.set(key(i), i);
          next.push(i);
        }
      }

      if (truncated) {
        break;
      }
    }

    frontier = next;
  }

  const rules: CompiledRule[] = [];
  for (const pattern of [...closure.values()].sort((a, b) => key(a).localeCompare(key(b)))) {
    if (!blocks.some((b) => within(pattern, b))) {
      continue; // nada bloqueia esta região: regra desnecessária
    }

    const blocked = active.some(
      (s) =>
        s.rules.some((r) => !r.isException && within(pattern, r)) &&
        !s.rules.some((r) => r.isException && within(pattern, r)),
    );
    rules.push({ pattern, decision: blocked ? "block" : "allow", priority: 1 + specificity(pattern) });
  }

  if (rules.length > maxRules) {
    // Mantém os bloqueios mais gerais primeiro (lado seguro: bloquear mais, não menos).
    rules.sort((a, b) => (a.decision === b.decision ? a.priority - b.priority : a.decision === "block" ? -1 : 1));
    rules.length = maxRules;
    truncated = true;
  }

  return { rules, truncated };
}

/** Simula a avaliação do DNR (regra de maior prioridade vence). Usado nos testes. */
export function simulateDnr(rules: readonly CompiledRule[], url: string): Decision {
  let best: CompiledRule | null = null;
  for (const rule of rules) {
    if (new RegExp(toRegex(rule.pattern), "i").test(url) && (best === null || rule.priority > best.priority)) {
      best = rule;
    }
  }

  return best?.decision ?? "allow";
}
