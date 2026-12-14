// Checks the Cloudflare Access token on dashboard requests, so the dashboard stays private even if
// the Access application were removed or misconfigured. Fails closed: without the team domain and
// audience tag configured, every dashboard request is refused. Uses WebCrypto, no dependencies.

interface Jwk extends JsonWebKey {
	kid?: string;
}

const KEYS_TTL_MS = 60 * 60_000;
const SKEW_S = 60;

let keys: { team: string; fetchedAt: number; byKid: Map<string, CryptoKey> } | null = null;

function base64UrlDecode(part: string): Uint8Array {
	const base64 = part.replace(/-/g, "+").replace(/_/g, "/").padEnd(Math.ceil(part.length / 4) * 4, "=");
	const binary = atob(base64);
	const bytes = new Uint8Array(binary.length);
	for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
	return bytes;
}

function decodeJson(part: string): Record<string, unknown> {
	return JSON.parse(new TextDecoder().decode(base64UrlDecode(part))) as Record<string, unknown>;
}

async function loadKeys(team: string, force: boolean): Promise<Map<string, CryptoKey>> {
	if (!force && keys && keys.team === team && Date.now() - keys.fetchedAt < KEYS_TTL_MS) return keys.byKid;
	const response = await fetch(`${team}/cdn-cgi/access/certs`, { signal: AbortSignal.timeout(3000) });
	if (!response.ok) throw new Error("Couldn't load Access keys");
	const { keys: jwks } = (await response.json()) as { keys?: Jwk[] };
	const byKid = new Map<string, CryptoKey>();
	for (const jwk of jwks ?? []) {
		if (!jwk.kid || jwk.kty !== "RSA") continue;
		byKid.set(
			jwk.kid,
			await crypto.subtle.importKey("jwk", jwk, { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" }, false, ["verify"]),
		);
	}
	keys = { team, fetchedAt: Date.now(), byKid };
	return byKid;
}

export interface AccessConfig {
	/** https://<team>.cloudflareaccess.com */
	teamDomain: string | undefined;
	/** The Access application's audience (AUD) tag. */
	audience: string | undefined;
}

/** The signed-in email, or null if the request doesn't carry a valid Access token for this application. */
export async function verifyAccess(request: Request, config: AccessConfig): Promise<string | null> {
	const team = config.teamDomain?.replace(/\/+$/, "");
	const audience = config.audience;
	if (!team || !/^https:\/\/[a-z0-9-]+\.cloudflareaccess\.com$/.test(team) || !audience) return null;

	const token = request.headers.get("cf-access-jwt-assertion");
	if (!token) return null;
	const parts = token.split(".");
	if (parts.length !== 3) return null;

	try {
		const header = decodeJson(parts[0]);
		const payload = decodeJson(parts[1]);
		if (header.alg !== "RS256" || typeof header.kid !== "string") return null;

		let key = (await loadKeys(team, false)).get(header.kid);
		if (!key) key = (await loadKeys(team, true)).get(header.kid); // Access rotates its keys.
		if (!key) return null;

		const signed = new TextEncoder().encode(`${parts[0]}.${parts[1]}`);
		const valid = await crypto.subtle.verify("RSASSA-PKCS1-v1_5", key, base64UrlDecode(parts[2]), signed);
		if (!valid) return null;

		const now = Date.now() / 1000;
		const aud = Array.isArray(payload.aud) ? payload.aud : [payload.aud];
		if (!aud.includes(audience)) return null;
		if (payload.iss !== team) return null;
		if (typeof payload.exp !== "number" || payload.exp < now - SKEW_S) return null;
		if (typeof payload.nbf === "number" && payload.nbf > now + SKEW_S) return null;
		return typeof payload.email === "string" ? payload.email : "signed in";
	} catch {
		return null;
	}
}
