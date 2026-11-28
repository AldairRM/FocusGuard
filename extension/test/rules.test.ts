import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { blockingSessions, compile, simulateDnr, toRegex, type SiteRule, type WebSession } from "../src/rules.js";

const now = Date.parse("2026-11-28T12:00:00Z");
const later = "2026-11-28T13:00:00Z";
let nextId = 0;

function rule(pattern: string, options: { exception?: boolean; exact?: boolean } = {}): SiteRule {
  const slash = pattern.indexOf("/");
  return {
    id: `r${++nextId}`,
    host: slash < 0 ? pattern : pattern.slice(0, slash),
    path: slash < 0 ? "" : pattern.slice(slash),
    includeSubdomains: !options.exact,
    isException: options.exception ?? false,
  };
}

function session(profileName: string, rules: SiteRule[], endsAtUtc = later): WebSession {
  return { sessionId: profileName, profileName, endsAtUtc, isScheduled: false, rules };
}

const blocked = (url: string, sessions: WebSession[]): boolean => blockingSessions(url, sessions, now).length > 0;

describe("correspondência", () => {
  it("bloqueia o domínio e subdomínios, mas nunca domínios parecidos", () => {
    const s = [session("Trabalho", [rule("youtube.com")])];
    assert.ok(blocked("https://youtube.com/", s));
    assert.ok(blocked("https://www.youtube.com/watch?v=1", s));
    assert.ok(blocked("https://m.youtube.com/", s));
    assert.ok(blocked("http://YOUTUBE.com:8080/x", s));
    assert.ok(!blocked("https://notyoutube.com/", s));
    assert.ok(!blocked("https://youtube.com.evil.example/", s));
    assert.ok(!blocked("chrome://settings", s));
  });

  it("sem subdomínios, só o host exato (www é equivalente)", () => {
    const s = [session("Trabalho", [rule("example.com", { exact: true })])];
    assert.ok(blocked("https://example.com/a", s));
    assert.ok(blocked("https://www.example.com/a", s));
    assert.ok(!blocked("https://app.example.com/a", s));
  });

  it("caminho é prefixo por segmento, sem distinção de maiúsculas", () => {
    const s = [session("Trabalho", [rule("youtube.com/shorts")])];
    assert.ok(blocked("https://www.youtube.com/shorts", s));
    assert.ok(blocked("https://www.youtube.com/shorts/abc123", s));
    assert.ok(blocked("https://www.youtube.com/Shorts/ABC?feature=share", s));
    assert.ok(!blocked("https://www.youtube.com/shortsx", s));
    assert.ok(!blocked("https://www.youtube.com/watch?v=shorts", s));
  });

  it("exceção do perfil libera só dentro do próprio perfil", () => {
    const work = session("Trabalho", [rule("reddit.com"), rule("reddit.com/r/dotnet", { exception: true })]);
    assert.ok(!blocked("https://www.reddit.com/r/dotnet/comments/1", [work]));
    assert.ok(blocked("https://www.reddit.com/r/games", [work]));

    const study = session("Estudos", [rule("reddit.com")]);
    assert.ok(blocked("https://www.reddit.com/r/dotnet/comments/1", [work, study]));
  });

  it("sessão expirada não bloqueia", () => {
    const s = [session("Trabalho", [rule("youtube.com")], "2026-11-28T11:59:59Z")];
    assert.ok(!blocked("https://youtube.com/", s));
  });

  it("retorna as sessões que bloqueiam, a mais longa primeiro", () => {
    const a = session("A", [rule("x.com")], "2026-11-28T12:30:00Z");
    const b = session("B", [rule("x.com")], "2026-11-28T14:00:00Z");
    assert.deepEqual(blockingSessions("https://x.com", [a, b], now).map((s) => s.profileName), ["B", "A"]);
  });
});

describe("regex DNR", () => {
  it("corresponde à URL inteira e respeita os limites de host e caminho", () => {
    const sub = new RegExp(toRegex({ host: "youtube.com", includeSubdomains: true, path: "/shorts" }), "i");
    assert.ok(sub.test("https://m.youtube.com/shorts/abc?x=1#y"));
    assert.ok(sub.test("https://youtube.com:443/shorts"));
    assert.ok(!sub.test("https://notyoutube.com/shorts"));
    assert.ok(!sub.test("https://youtube.com/shortsx"));
    assert.ok(!sub.test("https://youtube.com.evil.example/shorts"));

    const exact = new RegExp(toRegex({ host: "example.com", includeSubdomains: false, path: "" }), "i");
    assert.ok(exact.test("https://www.example.com/"));
    assert.ok(exact.test("https://example.com"));
    assert.ok(!exact.test("https://app.example.com/"));
  });
});

describe("compilação para DNR", () => {
  const urls = [
    "https://reddit.com/",
    "https://www.reddit.com/r/dotnet",
    "https://www.reddit.com/r/dotnet/comments/1",
    "https://old.reddit.com/r/dotnet",
    "https://www.reddit.com/r/games",
    "https://www.reddit.com/r/dotnetcore",
    "https://youtube.com/",
    "https://www.youtube.com/shorts/abc",
    "https://m.youtube.com/shorts",
    "https://www.youtube.com/watch?v=1",
    "https://music.youtube.com/",
    "https://music.youtube.com/shorts/1",
    "https://notyoutube.com/shorts",
    "https://news.example.com/sports/today",
    "https://news.example.com/politics",
    "https://example.com/sports",
    "https://github.com/",
  ];

  const scenarios: Record<string, WebSession[]> = {
    "bloqueio simples": [session("A", [rule("youtube.com")])],
    "caminho com exceção": [session("A", [rule("reddit.com"), rule("reddit.com/r/dotnet", { exception: true })])],
    "exceção de um perfil não libera outro": [
      session("A", [rule("reddit.com"), rule("reddit.com/r/dotnet", { exception: true })]),
      session("B", [rule("reddit.com/r")]),
    ],
    "exceções sobrepostas em dois perfis": [
      session("A", [rule("reddit.com"), rule("reddit.com/r/dotnet", { exception: true })]),
      session("B", [rule("reddit.com/r"), rule("reddit.com/r/dotnet/comments", { exception: true })]),
    ],
    "três perfis aninhados": [
      session("A", [rule("youtube.com"), rule("music.youtube.com", { exception: true })]),
      session("B", [rule("youtube.com/shorts")]),
      session("C", [rule("music.youtube.com", { exact: true }), rule("youtube.com/shorts", { exception: true })]),
    ],
    "subdomínio exato e caminho": [
      session("A", [rule("example.com"), rule("news.example.com/politics", { exception: true, exact: true })]),
      session("B", [rule("news.example.com/sports", { exact: true })]),
    ],
  };

  for (const [name, sessions] of Object.entries(scenarios)) {
    it(`DNR decide igual à regra de precedência: ${name}`, () => {
      const { rules, truncated } = compile(sessions, now);
      assert.equal(truncated, false);
      for (const url of urls) {
        const expected = blocked(url, sessions) ? "block" : "allow";
        assert.equal(simulateDnr(rules, url), expected, `${url} (${name})`);
      }
    });
  }

  it("prioridades distintas para padrões que se sobrepõem", () => {
    const { rules } = compile(scenarios["três perfis aninhados"]!, now);
    for (const a of rules) {
      for (const b of rules) {
        if (a !== b && a.priority === b.priority) {
          // Mesma prioridade só é aceitável se nenhuma URL corresponde aos dois padrões.
          const both = urls.filter((u) => new RegExp(toRegex(a.pattern), "i").test(u) && new RegExp(toRegex(b.pattern), "i").test(u));
          assert.deepEqual(both, []);
        }
      }
    }
  });

  it("sem bloqueios ou só com sessões expiradas, nenhuma regra", () => {
    assert.deepEqual(compile([session("A", [rule("x.com", { exception: true })])], now).rules, []);
    assert.deepEqual(compile([session("A", [rule("x.com")], "2026-11-28T11:00:00Z")], now).rules, []);
  });

  it("é determinística (mesmo estado gera as mesmas regras e IDs)", () => {
    const sessions = scenarios["exceções sobrepostas em dois perfis"]!;
    assert.deepEqual(compile(sessions, now), compile([...sessions].reverse(), now));
  });

  it("limite de regras mantém os bloqueios mais gerais", () => {
    const many = session("A", Array.from({ length: 30 }, (_, i) => rule(`site${i}.com`)));
    const { rules, truncated } = compile([many], now, 10);
    assert.equal(truncated, true);
    assert.equal(rules.length, 10);
    assert.ok(rules.every((r) => r.decision === "block"));
  });
});
