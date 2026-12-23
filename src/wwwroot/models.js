// Model catalogue helpers: families, display names and CAMRA client rates (token multipliers).
(function () {
  // Client rate = consumption multiplier on the token balance.
  const RATES = {
    "gpt-6.3-astra": 4.2, "gpt-6.2-astra": 4.2, "gpt-6.2-sol": 2.1, "gpt-6.1-sol": 4.2, "gpt-6.1-terra": 0.98,
    "gpt-6-astra": 14, "gpt-6-sol": 4.2, "gpt-6-luna": 0.532, "gpt-5.6-sol": 5.6, "gpt-5.6-terra": 2.1, "gpt-5.6-luna": 0.7,
    "claude-fable-5-2": 16.8, "claude-fable-5-1": 11.2, "claude-fable-5": 11.2, "claude-opus-5-5": 7, "claude-opus-5": 7,
    "claude-opus-4-8": 5.6, "claude-opus-4-7": 5.6, "claude-opus-4-6": 5.6,
    "claude-sonnet-5-5": 2.8, "claude-sonnet-5": 2.8, "claude-sonnet-4-6": 2.8, "claude-haiku-4-5": 1.26,
    "gemini-4-neon": 3.5, "gemini-4-carbon": 7, "gemini-4-argon": 7, "gemini-3.8-flash": 2.8, "gemini-3.7-flash": 2.8, "gemini-3.6-flash": 2.8, "gemini-3.1-pro": 2.8,
    "grok-4.7": 0.7, "grok-4.6": 0.7, "grok-4.5": 0.7,
    "glm-5.4": 2.1, "glm-5.3": 2.1, "glm-5.2": 2.1, "glm-5-turbo": 1.4, "glm-5.3-flash": 0.42,
    "kimi-k3.1-pro": 3.5, "kimi-k3": 3.5, "kimi-k2.7-code": 1.26,
    "qwen3.8-max": 3.5, "qwen3.8-flash": 0.98,
    "deepseek-v4-pro": 0.7, "deepseek-v4.1-flash": 0.14, "deepseek-v4-flash": 0.14,
    "mimo-v2.6-pro": 0.42, "mimo-v2.6-flash": 0.14, "minimax-m4": 0.434, "minimax-m3.1-flash": 0.42, "hy4-preview": 1.4,
    "camra-gpt": 4.2, "camra-arion": 3.5, "camra-beast": 3.5,
  };

  // only Camra's models are offered since 15/12/2026; older ones (past messages) fall under "Autres"
  const FAMILIES = [["CAMRA", /^camra/i]];

  function family(id) {
    for (const [name, re] of FAMILIES) if (re.test(id)) return name;
    return "Autres";
  }

  function pretty(id) {
    if (/^camra-/i.test(id)) { const n = id.slice(6); return "CAMRA " + (/^gpt$/i.test(n) ? "GPT" : n.replace(/^\w/, c => c.toUpperCase())); }
    let s = id.replace(/^gpt-/i, "GPT-").replace(/^claude-/i, "Claude ").replace(/^gemini-/i, "Gemini ").replace(/^grok-/i, "Grok ")
      .replace(/^deepseek-/i, "DeepSeek ").replace(/^glm-/i, "GLM-").replace(/^kimi-/i, "Kimi ").replace(/^qwen/i, "Qwen")
      .replace(/^mimo-/i, "MiMo ").replace(/^minimax-/i, "MiniMax ");
    // claude-opus-5-5 -> Claude Opus 5.5
    s = s.replace(/(Claude )(\w+)-(\d+)-(\d+)$/, (_, a, b, c, d) => a + b[0].toUpperCase() + b.slice(1) + " " + c + "." + d)
         .replace(/(Claude )(\w+)-(\d+)$/, (_, a, b, c) => a + b[0].toUpperCase() + b.slice(1) + " " + c);
    s = s.replace(/-(astra|sol|luna|terra|neon|carbon|argon|flash|pro|turbo|max|code|preview)/gi, (_, w) => " " + w[0].toUpperCase() + w.slice(1));
    return s;
  }

  // Since 15/12/2026 Camra only sells its own models: the provider's other models are not offered in the app.
  // RATES keeps the old ones so past messages still show their cost.
  const sold = id => /^camra-/i.test(id || "");
  const DEFAULT = "camra-gpt";

  function normalize(list) {
    const ids = (list || []).map(m => typeof m === "string" ? m : (m.id || m.name)).filter(Boolean);
    return [...new Set(ids)].filter(sold)
      .map(id => ({ id, name: pretty(id), family: family(id), rate: RATES[id] }));
  }

  // What a conversation costs on the balance: tokens × rate of the model that answered. The totals also hold what no message
  // shows any more (summary, answer written again). Same count and same rates as camra.fr (camra-api, rates.js): change both.
  const count = v => (Number(v) > 0 ? Number(v) : 0);
  function costOf(s) {
    const rate = id => RATES[id] ?? 1;
    let cost = 0, seen = 0;
    for (const m of (s && s.messages) || []) {
      if (!m || !m.usage) continue;
      const n = count(m.usage.prompt) + count(m.usage.completion);
      seen += n; cost += n * rate(m.model || s.model);
    }
    return cost + Math.max(0, count(s && s.promptTokens) + count(s && s.completionTokens) - seen) * rate(s && s.model);
  }

  const FALLBACK = Object.keys(RATES).filter(sold);
  window.Models = { RATES, costOf, family, pretty, normalize, FALLBACK, sold, DEFAULT, FAMILY_ORDER: FAMILIES.map(f => f[0]).concat("Autres") };
})();
