// RunWise food search proxy: the app sends a search term, this function asks FatSecret with
// credentials only the server knows. Only signed-in RunWise users can call it.
//
// Uses FatSecret's OAuth 1.0 (signed requests), which needs no IP whitelist, so it works from
// Edge Functions whose outgoing IP address changes.
//
// Deploy:  npx supabase functions deploy food-search --project-ref msfowrhtwzlltjszjcqg --no-verify-jwt
// Keys:    npx supabase secrets set FATSECRET_CONSUMER_KEY=... FATSECRET_CONSUMER_SECRET=... --project-ref msfowrhtwzlltjszjcqg
// (--no-verify-jwt because the user is checked below with supabase.auth.getUser)
//
// Philippine foods: npx supabase secrets set FATSECRET_REGION=PH --project-ref msfowrhtwzlltjszjcqg
// Regional data is a FatSecret Premier feature; if the key isn't allowed, searches fall back to US data.

import { createClient } from "jsr:@supabase/supabase-js@2";

const API = "https://platform.fatsecret.com/rest/server.api";
const MAX_QUERY_CHARS = 100;
const MAX_RESULTS = 30;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

// OAuth 1.0 needs RFC 3986 percent-encoding (encodeURIComponent leaves !'()* alone)
const enc = (s: string) =>
  encodeURIComponent(s).replace(/[!'()*]/g, (c) => "%" + c.charCodeAt(0).toString(16).toUpperCase());

// Builds a GET URL signed with HMAC-SHA1, as FatSecret's OAuth 1.0 expects
async function signedUrl(params: Record<string, string>, consumerKey: string, consumerSecret: string) {
  const all: Record<string, string> = {
    ...params,
    oauth_consumer_key: consumerKey,
    oauth_nonce: crypto.randomUUID().replaceAll("-", ""),
    oauth_signature_method: "HMAC-SHA1",
    oauth_timestamp: Math.floor(Date.now() / 1000).toString(),
    oauth_version: "1.0",
  };
  const query = Object.keys(all).sort().map((k) => `${enc(k)}=${enc(all[k])}`).join("&");
  const base = `GET&${enc(API)}&${enc(query)}`;

  const key = await crypto.subtle.importKey(
    "raw",
    new TextEncoder().encode(`${enc(consumerSecret)}&`),   // no token secret: empty after "&"
    { name: "HMAC", hash: "SHA-1" },
    false,
    ["sign"],
  );
  const sig = new Uint8Array(await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(base)));
  return `${API}?${query}&oauth_signature=${enc(btoa(String.fromCharCode(...sig)))}`;
}

// FatSecret puts nutrition in text: "Per 100g - Calories: 165kcal | Fat: 3.57g | Carbs: 0.00g | Protein: 31.02g"
function number(description: string, label: string): number | null {
  const m = description.match(new RegExp(`${label}:\\s*([\\d.]+)`, "i"));
  return m ? Number(m[1]) : null;
}

Deno.serve(async (req) => {
  if (req.method !== "GET") return json({ error: "Method not allowed" }, 405);

  // 1. Only signed-in users
  const token = req.headers.get("Authorization")?.replace(/^Bearer\s+/i, "");
  if (!token) return json({ error: "Not signed in" }, 401);
  const supabase = createClient(Deno.env.get("SUPABASE_URL")!, Deno.env.get("SUPABASE_ANON_KEY")!);
  const { data, error } = await supabase.auth.getUser(token);
  if (error || !data.user) return json({ error: "Not signed in" }, 401);

  // 2. A short search term
  const url = new URL(req.url);
  const q = url.searchParams.get("q")?.trim() ?? "";
  if (!q || q.length > MAX_QUERY_CHARS) return json({ error: "Missing or too long q" }, 400);
  const max = Math.min(Math.max(Number(url.searchParams.get("max")) || 20, 1), MAX_RESULTS);

  // 3. Ask FatSecret with the secret credentials
  const consumerKey = Deno.env.get("FATSECRET_CONSUMER_KEY");
  const consumerSecret = Deno.env.get("FATSECRET_CONSUMER_SECRET");
  if (!consumerKey || !consumerSecret) return json({ error: "Server is missing FatSecret credentials" }, 500);

  const base: Record<string, string> = { search_expression: q, format: "json", max_results: String(max) };

  const call = async (params: Record<string, string>) => {
    const res = await fetch(await signedUrl({ ...base, ...params }, consumerKey, consumerSecret));
    const body = await res.json().catch(() => null);
    // FatSecret reports errors with HTTP 200 and an "error" object
    return { ok: res.ok && !body?.error, status: res.status, body };
  };

  // Best first, each falling back to the next if this key isn't allowed to use it:
  //  - foods.search.v3 lists every serving size ("1 large", "1 cup", "100 g") but is a Premier method
  //  - foods.search (v1) works on every plan but gives a single serving, often "per 100 g"
  //  - region (FATSECRET_REGION=PH for Philippine foods) is also a Premier feature
  const region = Deno.env.get("FATSECRET_REGION")?.trim();
  const attempts: { label: string; v3: boolean; params: Record<string, string> }[] = [];
  for (const v3 of [true, false]) {
    const method = v3 ? { method: "foods.search.v3", flag_default_serving: "true" } : { method: "foods.search" };
    if (region) attempts.push({ label: `${method.method} region ${region}`, v3, params: { ...method, region } });
    attempts.push({ label: method.method, v3, params: method });
  }

  let result: Awaited<ReturnType<typeof call>> | null = null;
  let used: (typeof attempts)[number] | null = null;
  for (const attempt of attempts) {
    result = await call(attempt.params);
    if (result.ok) { used = attempt; break; }
    console.warn(`FatSecret ${attempt.label} failed:`, JSON.stringify(result.body?.error ?? result.body));
  }
  if (!result?.ok || !used) {
    console.error("FatSecret error", result?.status, JSON.stringify(result?.body?.error ?? result?.body));
    return json({ error: "Food search failed" }, 502);
  }

  // 4. A simple list for the app. One result comes back as an object, several as an array.
  const items = (used.v3 ? fromV3(result.body) : fromV1(result.body))
    .filter((f) => f.name && f.calories !== null);

  return json({ foods: items, source: "fatsecret", method: used.label });
});

// serving: "1 large"; amount + unit: its weight (50, "g") when known, so the app can show "1 large = 50 g"
type Food = {
  id: string; name: string; brand: string | null; type: string | null;
  serving: string; amount: number | null; unit: string | null;
  calories: number | null; fat: number | null; carbs: number | null; protein: number | null;
};

const num = (v: unknown) => (v === undefined || v === null || v === "" ? null : Number(v));
const list = <T>(v: T | T[] | undefined): T[] => (v === undefined ? [] : [v].flat() as T[]);

// v1: nutrition is text, "Per 100g - Calories: 165kcal | Fat: 3.57g | Carbs: 0.00g | Protein: 31.02g"
function fromV1(body: any): Food[] {
  return list<Record<string, string>>(body?.foods?.food).map((f) => {
    const d = f.food_description ?? "";
    return {
      id: f.food_id, name: f.food_name, brand: f.brand_name ?? null, type: f.food_type ?? null,
      serving: d.split(" - ")[0].replace(/^Per\s+/i, "").trim(), amount: null, unit: null,
      calories: number(d, "Calories"), fat: number(d, "Fat"), carbs: number(d, "Carbs"), protein: number(d, "Protein"),
    };
  });
}

// Weight-only servings ("100 g") are a last resort: people think in eggs, cups and pieces
const WEIGHT_ONLY = /^(g|grams?|ml|oz|lb|kg|fl oz)$/i;

// v3: every food has a list of servings; use the most common one ("1 large" for an egg)
function fromV3(body: any): Food[] {
  return list<any>(body?.foods_search?.results?.food).map((f) => {
    const servings = list<Record<string, string>>(f?.servings?.serving);
    const s = servings.find((x) => x.is_default === "1")
      ?? servings.find((x) => !WEIGHT_ONLY.test((x.measurement_description ?? "").trim()))
      ?? servings[0];

    // The weight goes in amount/unit, unless the serving already is a weight ("100 g")
    const serving = s?.serving_description?.trim() ?? "";
    const isWeight = /\d\s*(g|ml|oz)\b/i.test(serving);
    const amount = isWeight ? null : num(s?.metric_serving_amount);

    return {
      id: f.food_id, name: f.food_name, brand: f.brand_name ?? null, type: f.food_type ?? null,
      serving, amount, unit: amount ? (s?.metric_serving_unit ?? "g") : null,
      calories: num(s?.calories), fat: num(s?.fat), carbs: num(s?.carbohydrate), protein: num(s?.protein),
    };
  });
}
