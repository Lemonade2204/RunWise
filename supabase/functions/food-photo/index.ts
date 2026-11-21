// RunWise food photo recognition: the app sends one food photo, this function asks a Groq vision
// model what's on the plate and roughly how much, and returns calorie estimates per item.
// The Groq key stays on the server (same GROQ_API_KEY secret as ai-chat). Signed-in users only.
//
// Deploy:  npx supabase functions deploy food-photo --project-ref msfowrhtwzlltjszjcqg --no-verify-jwt
// (--no-verify-jwt because the user is checked below with supabase.auth.getUser)

import { createClient } from "jsr:@supabase/supabase-js@2";

const GROQ_URL = "https://api.groq.com/openai/v1/chat/completions";
const MODEL = "qwen/qwen3.8-27b";            // Groq vision model; fixed here so the app can't pick another
const MAX_IMAGE_CHARS = 1_500_000;           // ~1.1 MB JPEG as base64; the app sends ~150–300 KB
const MAX_ITEMS = 6;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const PROMPT = `You are a nutrition assistant for a Filipino running app.
Look at this photo and list the foods and drinks you can see, as a person would log them.
Recognise Filipino dishes by their usual names (e.g. chicken adobo, sinigang na baboy, pancit bihon, tapsilog, lumpia).
For each item estimate the portion visible in the photo and its calories.
If the photo does not show food or drink, return an empty "items" list.

Reply with ONLY this JSON, no other text:
{"description": "<short description of the plate, max 12 words>",
 "items": [{"name": "<food name>", "portion": "<e.g. 1 cup, 1 piece, 1 plate>", "grams": <number or null>,
            "calories": <number>, "protein": <grams or null>, "carbs": <grams or null>, "fat": <grams or null>,
            "confidence": "<high|medium|low>"}]}`;

// The model sometimes wraps the JSON in text or code fences: take the outermost {...}
function parseJson(text: string): any | null {
  const start = text.indexOf("{"), end = text.lastIndexOf("}");
  if (start < 0 || end <= start) return null;
  try { return JSON.parse(text.slice(start, end + 1)); } catch { return null; }
}

const num = (v: unknown, max: number): number | null => {
  const n = typeof v === "number" ? v : typeof v === "string" ? parseFloat(v) : NaN;
  return Number.isFinite(n) && n >= 0 && n <= max ? Math.round(n) : null;
};
const str = (v: unknown, max: number) => (typeof v === "string" ? v.trim().slice(0, max) : "");

Deno.serve(async (req) => {
  if (req.method !== "POST") return json({ error: "Method not allowed" }, 405);

  // 1. Only signed-in users
  const token = req.headers.get("Authorization")?.replace(/^Bearer\s+/i, "");
  if (!token) return json({ error: "Not signed in" }, 401);
  const supabase = createClient(Deno.env.get("SUPABASE_URL")!, Deno.env.get("SUPABASE_ANON_KEY")!);
  const { data, error } = await supabase.auth.getUser(token);
  if (error || !data.user) return json({ error: "Not signed in" }, 401);

  // 2. One JPEG, as base64, of a sensible size
  let image: unknown;
  try {
    ({ image } = await req.json());
  } catch {
    return json({ error: "Invalid JSON" }, 400);
  }
  if (typeof image !== "string" || image.length < 100 || image.length > MAX_IMAGE_CHARS || !/^[A-Za-z0-9+/=]+$/.test(image))
    return json({ error: "Invalid image" }, 400);

  // 3. Ask the vision model
  const groqKey = Deno.env.get("GROQ_API_KEY");
  if (!groqKey) return json({ error: "Server is missing GROQ_API_KEY" }, 500);

  const res = await fetch(GROQ_URL, {
    method: "POST",
    headers: { Authorization: `Bearer ${groqKey}`, "Content-Type": "application/json" },
    body: JSON.stringify({
      model: MODEL,
      messages: [{
        role: "user",
        content: [
          { type: "text", text: PROMPT },
          { type: "image_url", image_url: { url: `data:image/jpeg;base64,${image}` } },
        ],
      }],
      max_completion_tokens: 1024,
      temperature: 0.2,
    }),
  });
  if (!res.ok) {
    console.error("Groq error", res.status, await res.text());
    return json({ error: "AI request failed" }, 502);
  }

  const body = await res.json();
  const text = body?.choices?.[0]?.message?.content;
  const parsed = typeof text === "string" ? parseJson(text) : null;
  if (!parsed) {
    console.error("Unreadable model reply", text);
    return json({ error: "Couldn't read the AI reply" }, 502);
  }

  // 4. Only clean, bounded values go back to the app
  const items = (Array.isArray(parsed.items) ? parsed.items : [])
    .map((i: any) => ({
      name: str(i?.name, 60),
      portion: str(i?.portion, 40),
      grams: num(i?.grams, 3000),
      calories: num(i?.calories, 3000),
      protein: num(i?.protein, 300),
      carbs: num(i?.carbs, 500),
      fat: num(i?.fat, 300),
      confidence: ["high", "medium", "low"].includes(i?.confidence) ? i.confidence : "medium",
    }))
    .filter((i: any) => i.name && i.calories !== null && i.calories > 0)
    .slice(0, MAX_ITEMS);

  return json({ description: str(parsed.description, 120), items });
});
