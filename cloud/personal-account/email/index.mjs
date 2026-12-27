// The Pi sends a single fixed message type. Never accept a subject, body,
// link or sender from a request. The binding restricts verified destinations.
const route = "https://pilot.9to1.uk/internal/verification";
const sender = "verification@id.9to1.uk";
const reply = status => new Response(null, { status, headers: { "Cache-Control": "no-store" } });

async function permitted(request, key) {
  if (!key || key.length !== 64) return false;
  const encoder = new TextEncoder();
  const [provided, expected] = await Promise.all([
    crypto.subtle.digest("SHA-256", encoder.encode(request.headers.get("Authorization") || "")),
    crypto.subtle.digest("SHA-256", encoder.encode("Bearer " + key))
  ]);
  return crypto.subtle.timingSafeEqual(provided, expected);
}

async function payload(request) {
  if (!request.body || request.headers.get("Content-Type")?.split(";")[0].trim() !== "application/json")
    return null;
  const bytes = new Uint8Array(1024);
  let used = 0;
  for await (const chunk of request.body) {
    if (used + chunk.byteLength > bytes.length) return null;
    bytes.set(chunk, used);
    used += chunk.byteLength;
  }
  try {
    const record = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes.subarray(0, used)));
    if (!record || Object.keys(record).length !== 2 ||
        typeof record.code !== "string" || !/^[0-9]{6}$/.test(record.code) ||
        typeof record.recipient !== "string" || record.recipient.length > 254 ||
        !/^[A-Za-z0-9.!#$%&'*+/=?^_~{|}~-]+@[A-Za-z0-9.-]+$/.test(record.recipient)) return null;
    return record;
  } catch {
    return null;
  }
}

export default {
  async fetch(request, env) {
    if (request.method !== "POST" || request.url !== route ||
        !(await permitted(request, env.MAIL_KEY))) return reply(404);
    const input = await payload(request);
    if (!input) return reply(400);
    try {
      await env.VERIFICATION.send({
        to: input.recipient,
        from: sender,
        subject: "Your 9to1 verification code",
        text: "Your 9to1 code is " + input.code +
          ". It expires in five minutes.\n\nOnly enter this code in your 9to1 account screen. If you didn't request it, you can ignore this message."
      });
      return reply(204);
    } catch {
      console.warn(JSON.stringify({ event: "verification-delivery-unavailable" }));
      return reply(503);
    }
  }
};
