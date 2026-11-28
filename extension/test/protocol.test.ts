import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { parseHostMessage } from "../src/protocol.js";

const validRule = { id: "8f6c", host: "youtube.com", includeSubdomains: true, path: "/shorts", isException: false };
const validSession = {
  sessionId: "a1",
  profileName: "Trabalho",
  endsAtUtc: "2026-11-28T18:00:00+00:00",
  isScheduled: true,
  rules: [validRule],
};
const state = (sessions: unknown[], extra: object = {}): unknown => ({
  type: "state",
  protocolVersion: 1,
  generatedAtUtc: "2026-11-28T12:00:00+00:00",
  sessions,
  ...extra,
});

describe("validação das mensagens do host", () => {
  it("aceita estado válido", () => {
    const message = parseHostMessage(state([validSession]));
    assert.equal(message?.type, "state");
    assert.equal(message?.type === "state" ? message.sessions[0]?.rules[0]?.path : null, "/shorts");
  });

  it("rejeita versão diferente", () => {
    assert.equal(parseHostMessage(state([validSession], { protocolVersion: 2 })), null);
  });

  it("rejeita o estado inteiro se uma regra é inválida", () => {
    for (const bad of [
      { ...validRule, host: "You Tube.com" },
      { ...validRule, host: "-x.com" },
      { ...validRule, path: "shorts" },
      { ...validRule, path: "/a b" },
      { ...validRule, path: "/a*" },
      { ...validRule, isException: "não" },
    ]) {
      assert.equal(parseHostMessage(state([{ ...validSession, rules: [bad] }])), null, JSON.stringify(bad));
    }
  });

  it("rejeita sessão malformada e listas grandes demais", () => {
    assert.equal(parseHostMessage(state([{ ...validSession, endsAtUtc: "amanhã" }])), null);
    assert.equal(parseHostMessage(state(Array.from({ length: 101 }, () => validSession))), null);
    assert.equal(parseHostMessage(state("x" as unknown as unknown[])), null);
  });

  it("aceita status, hello e error; recusa tipos desconhecidos", () => {
    assert.deepEqual(parseHostMessage({ type: "status", connected: false, message: "fechado" }), {
      type: "status",
      connected: false,
      message: "fechado",
    });
    assert.equal(parseHostMessage({ type: "hello", protocolVersion: 1, sender: "FocusGuard" })?.type, "hello");
    assert.equal(parseHostMessage({ type: "error", code: "x", message: "y" })?.type, "error");
    assert.equal(parseHostMessage({ type: "endSession" }), null);
    assert.equal(parseHostMessage(null), null);
    assert.equal(parseHostMessage([1]), null);
  });
});
