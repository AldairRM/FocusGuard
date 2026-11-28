// Contrato com o NativeHost (versão 1). Toda mensagem recebida é validada; uma mensagem inválida é
// descartada e as últimas regras válidas continuam em vigor.
import type { SiteRule, WebSession } from "./rules.js";

export const ProtocolVersion = 1;
export const NativeHostName = "com.focusguard.host";

const MaxSessions = 100;
const MaxRulesPerSession = 500;
const HostPattern = /^(?=.{1,253}$)[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*$/;

export type HostMessage =
  | { readonly type: "state"; readonly generatedAtUtc: string; readonly sessions: WebSession[] }
  | { readonly type: "status"; readonly connected: boolean; readonly message: string }
  | { readonly type: "hello"; readonly sender: string }
  | { readonly type: "error"; readonly code: string; readonly message: string };

type Json = Record<string, unknown>;

function isObject(value: unknown): value is Json {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function isString(value: unknown, maxLength = 500): value is string {
  return typeof value === "string" && value.length <= maxLength;
}

function isTimestamp(value: unknown): value is string {
  return isString(value, 64) && Number.isFinite(Date.parse(value));
}

function parseRule(value: unknown): SiteRule | null {
  if (
    !isObject(value) ||
    !isString(value.id, 64) ||
    !isString(value.host, 253) ||
    !HostPattern.test(value.host) ||
    typeof value.includeSubdomains !== "boolean" ||
    !isString(value.path, 200) ||
    (value.path !== "" && (!value.path.startsWith("/") || /[\s?#*]/.test(value.path))) ||
    typeof value.isException !== "boolean"
  ) {
    return null;
  }

  return {
    id: value.id,
    host: value.host,
    includeSubdomains: value.includeSubdomains,
    path: value.path.toLowerCase(),
    isException: value.isException,
  };
}

function parseSession(value: unknown): WebSession | null {
  if (
    !isObject(value) ||
    !isString(value.sessionId, 64) ||
    !isString(value.profileName, 200) ||
    !isTimestamp(value.endsAtUtc) ||
    typeof value.isScheduled !== "boolean" ||
    !Array.isArray(value.rules) ||
    value.rules.length > MaxRulesPerSession
  ) {
    return null;
  }

  const rules: SiteRule[] = [];
  for (const raw of value.rules) {
    const rule = parseRule(raw);
    if (rule === null) {
      return null;
    }

    rules.push(rule);
  }

  return {
    sessionId: value.sessionId,
    profileName: value.profileName,
    endsAtUtc: value.endsAtUtc,
    isScheduled: value.isScheduled,
    rules,
  };
}

/** Valida uma mensagem do host. Retorna null se não segue o contrato. */
export function parseHostMessage(value: unknown): HostMessage | null {
  if (!isObject(value) || !isString(value.type, 32)) {
    return null;
  }

  switch (value.type) {
    case "state": {
      if (value.protocolVersion !== ProtocolVersion || !isTimestamp(value.generatedAtUtc) || !Array.isArray(value.sessions) || value.sessions.length > MaxSessions) {
        return null;
      }

      const sessions: WebSession[] = [];
      for (const raw of value.sessions) {
        const session = parseSession(raw);
        if (session === null) {
          return null; // estado parcial nunca é aplicado
        }

        sessions.push(session);
      }

      return { type: "state", generatedAtUtc: value.generatedAtUtc, sessions };
    }

    case "status":
      return typeof value.connected === "boolean" && isString(value.message)
        ? { type: "status", connected: value.connected, message: value.message }
        : null;

    case "hello":
      return value.protocolVersion === ProtocolVersion && isString(value.sender, 100) ? { type: "hello", sender: value.sender } : null;

    case "error":
      return isString(value.code, 64) && isString(value.message) ? { type: "error", code: value.code, message: value.message } : null;

    default:
      return null;
  }
}

export function helloRequest(extensionVersion: string): object {
  return { type: "hello", protocolVersion: ProtocolVersion, extensionVersion };
}

export function getStateRequest(): object {
  return { type: "getState", protocolVersion: ProtocolVersion };
}
