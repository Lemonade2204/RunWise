// RunWise AI proxy: the app sends a prompt, this function calls Groq with a key that only the
// server knows. Only signed-in RunWise users can call it.
//
// Deploy:  npx supabase functions deploy ai-chat --project-ref msfowrhtwzlltjszjcqg --no-verify-jwt
// Key:     npx supabase secrets set GROQ_API_KEY=gsk_... --project-ref msfowrhtwzlltjszjcqg
// (--no-verify-jwt because the user is checked below with supabase.auth.getUser)

import { createClient } from "jsr:@supabase/supabase-js@2";

const GROQ_URL = "https://api.groq.com/openai/v1/chat/completions";
const MODEL = "openai/gpt-oss-120b";   // fixed here so the app can't pick a more expensive model
const MAX_PROMPT_CHARS = 4000;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

Deno.serve(async (req) => {
  if (req.method !== "POST") return json({ error: "Method not allowed" }, 405);

  // 1. Only signed-in users
  const token = req.headers.get("Authorization")?.replace(/^Bearer\s+/i, "");
  if (!token) return json({ error: "Not signed in" }, 401);
  const supabase = createClient(Deno.env.get("SUPABASE_URL")!, Deno.env.get("SUPABASE_ANON_KEY")!);
  const { data, error } = await supabase.auth.getUser(token);
  if (error || !data.user) return json({ error: "Not signed in" }, 401);

  // 2. A single, reasonably sized prompt
  let prompt: unknown;
  try {
    ({ prompt } = await req.json());
  } catch {
    return json({ error: "Invalid JSON" }, 400);
  }
  if (typeof prompt !== "string" || !prompt.trim() || prompt.length > MAX_PROMPT_CHARS)
    return json({ error: "Invalid prompt" }, 400);

  // 3. Call Groq with the secret key
  const groqKey = Deno.env.get("GROQ_API_KEY");
  if (!groqKey) return json({ error: "Server is missing GROQ_API_KEY" }, 500);

  const res = await fetch(GROQ_URL, {
    method: "POST",
    headers: { Authorization: `Bearer ${groqKey}`, "Content-Type": "application/json" },
    body: JSON.stringify({
      model: MODEL,
      messages: [{ role: "user", content: prompt }],
      max_completion_tokens: 1024,
      reasoning_effort: "low",
    }),
  });
  if (!res.ok) {
    console.error("Groq error", res.status, await res.text());
    return json({ error: "AI request failed" }, 502);
  }

  const body = await res.json();
  const text = body?.choices?.[0]?.message?.content;
  return json({ text: typeof text === "string" ? text : null });
});
