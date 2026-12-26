const crypto = require('crypto');
const dns = require('dns');
const http = require('http');
const https = require('https');
const net = require('net');
const { URL } = require('url');

/**
 * Bounded Map with LRU eviction and optional expiration predicate.
 */
class BoundedMap extends Map {
    constructor(maxSize = 500, isExpired = null) {
        super();
        this.maxSize = Math.max(1, maxSize);
        this.isExpired = typeof isExpired === 'function' ? isExpired : null;
    }

    has(key) {
        if (!super.has(key)) return false;
        if (this.isExpired && this.isExpired(super.get(key))) {
            super.delete(key);
            return false;
        }
        return true;
    }

    get(key) {
        if (!super.has(key)) return undefined;
        const val = super.get(key);
        if (this.isExpired && this.isExpired(val)) {
            super.delete(key);
            return undefined;
        }
        super.delete(key);
        super.set(key, val);
        return val;
    }

    set(key, value) {
        if (super.has(key)) super.delete(key);
        super.set(key, value);
        if (this.size > this.maxSize) {
            if (this.isExpired) {
                for (const [k, v] of this.entries()) {
                    if (this.isExpired(v)) super.delete(k);
                }
            }
            while (this.size > this.maxSize) {
                const oldestKey = this.keys().next().value;
                super.delete(oldestKey);
            }
        }
        return this;
    }
}

const DOH_ENDPOINTS = [
    'https://cloudflare-dns.com/dns-query',
    'https://dns.google/resolve'
];
const DNS_TTL_MS = 5 * 60 * 1000;
const MAX_FETCH_BYTES = 16 * 1024 * 1024;
const dnsCache = new BoundedMap(200, (v) => !v || Date.now() - v.ts >= DNS_TTL_MS);

function isBlockedIpv4(ip) {
    const parts = ip.split('.').map((p) => Number(p));
    if (parts.length !== 4 || parts.some((n) => !Number.isInteger(n) || n < 0 || n > 255)) {
        return true;
    }
    const [a, b] = parts;
    if (a === 0 || a === 10 || a === 127 || a >= 224) return true; // 0/8, RFC1918, loopback, multicast+
    if (a === 100 && b >= 64 && b <= 127) return true; // CGNAT /10
    if (a === 169 && b === 254) return true; // Link-local / metadata
    if (a === 172 && b >= 16 && b <= 31) return true; // RFC1918
    if (a === 192 && b === 168) return true; // RFC1918
    return false;
}

function expandIpv6ToWords(ip) {
    let normalized = ip.toLowerCase();
    const lastColon = normalized.lastIndexOf(':');
    const tail = normalized.slice(lastColon + 1);
    if (tail.includes('.')) {
        const octets = tail.split('.').map((p) => Number(p));
        if (octets.length !== 4 || octets.some((n) => !Number.isInteger(n) || n < 0 || n > 255)) {
            return null;
        }
        const hi = ((octets[0] << 8) | octets[1]).toString(16);
        const lo = ((octets[2] << 8) | octets[3]).toString(16);
        normalized = `${normalized.slice(0, lastColon + 1)}${hi}:${lo}`;
    }

    const halves = normalized.split('::');
    if (halves.length > 2) return null;
    const left = halves[0] ? halves[0].split(':').filter(Boolean) : [];
    const right = halves.length === 2 && halves[1] ? halves[1].split(':').filter(Boolean) : [];
    const fillCount = 8 - (left.length + right.length);
    if ((halves.length === 1 && fillCount !== 0) || fillCount < 0) return null;
    const full = halves.length === 2 ? [...left, ...Array(fillCount).fill('0'), ...right] : left;
    return full.map((w) => parseInt(w, 16));
}

function isBlockedIp(rawIp) {
    let ip = String(rawIp || '').trim().replace(/^\[|\]$/g, '');
    const zoneIdx = ip.indexOf('%');
    if (zoneIdx !== -1) ip = ip.slice(0, zoneIdx);
    const family = net.isIP(ip);
    if (family === 4) return isBlockedIpv4(ip);
    if (family !== 6) return true;

    const words = expandIpv6ToWords(ip);
    if (!words) return true;

    const allZeroPrefix = words.slice(0, 5).every((w) => w === 0);
    // Unspecified (::), loopback (::1), IPv4-mapped (::ffff:*), IPv4-compatible (::a.b.c.d)
    if (allZeroPrefix && (words[5] === 0 || words[5] === 0xffff)) return true;
    // NAT64 (64:ff9b::/96 and local-use 64:ff9b:1::/48)
    if (words[0] === 0x0064 && words[1] === 0xff9b && ((words[2] === 0 && words[3] === 0 && words[4] === 0 && words[5] === 0) || words[2] === 0x0001)) return true;
    // Teredo (2001::/32) and 6to4 (2002::/16)
    if ((words[0] === 0x2001 && words[1] === 0x0000) || words[0] === 0x2002) return true;
    // ULA fc00::/7, link-local fe80::/10, multicast ff00::/8
    if ((words[0] & 0xfe00) === 0xfc00 || (words[0] & 0xffc0) === 0xfe80 || (words[0] & 0xff00) === 0xff00) return true;
    return false;
}

function isValidHostHeader(rawHost) {
    const host = String(rawHost || '').trim();
    if (!host || host.length > 255) return false;
    const ipv6Match = host.match(/^\[([0-9a-fA-F:]+)\](?::(\d{1,5}))?$/);
    if (ipv6Match) {
        if (net.isIP(ipv6Match[1]) !== 6) return false;
        const p = ipv6Match[2] !== undefined ? Number(ipv6Match[2]) : 1;
        return p >= 1 && p <= 65535;
    }
    const match = host.match(/^([a-zA-Z0-9](?:[a-zA-Z0-9.-]*[a-zA-Z0-9])?)(?::(\d{1,5}))?$/);
    if (!match || match[1].includes('..')) return false;
    const p = match[2] !== undefined ? Number(match[2]) : 1;
    return p >= 1 && p <= 65535;
}

function normalizeBaseUrl(reqHostOrBaseUrl, fallbackPort = process.env.PORT || 3000) {
    const raw = String(reqHostOrBaseUrl || '').trim().replace(/\/+$/, '');
    if (/^https?:\/\//i.test(raw)) {
        try {
            const u = new URL(raw);
            if ((u.protocol === 'http:' || u.protocol === 'https:') && isValidHostHeader(u.host)) {
                return `${u.protocol}//${u.host}`;
            }
        } catch {
            // Fall through to safe fallback
        }
    }
    const safeHost = isValidHostHeader(raw) ? raw : `127.0.0.1:${fallbackPort}`;
    return `http://${safeHost}`;
}

function getSafeBaseUrl(req, fallbackPort = process.env.PORT || 3000) {
    const configured = String(process.env.PUBLIC_BASE_URL || '').trim();
    if (configured) {
        try {
            const u = new URL(configured);
            if ((u.protocol === 'http:' || u.protocol === 'https:') && isValidHostHeader(u.host)) {
                return `${u.protocol}//${u.host}`;
            }
        } catch {
            // Ignore malformed PUBLIC_BASE_URL and derive safely from request
        }
    }
    const getHeader = (name) => {
        if (!req) return '';
        if (typeof req.get === 'function') return String(req.get(name) || '');
        if (req.headers) return String(req.headers[name.toLowerCase()] || '');
        return '';
    };
    const forwardedProto = getHeader('x-forwarded-proto').split(',')[0].trim().toLowerCase();
    const reqProto = String((req && req.protocol) || '').trim().toLowerCase();
    const scheme = (forwardedProto === 'https' || forwardedProto === 'http') ? forwardedProto : ((reqProto === 'https' || reqProto === 'http') ? reqProto : 'http');
    const rawHost = getHeader('host').trim();
    return `${scheme}://${isValidHostHeader(rawHost) ? rawHost : `127.0.0.1:${fallbackPort}`}`;
}

/**
 * Resolves an A record over DNS-over-HTTPS (TLS) so upstream hostnames are never queried over plain UDP.
 */
function resolveOverDoH(hostname) {
    const cached = dnsCache.get(hostname);
    if (cached && Date.now() - cached.ts < DNS_TTL_MS) {
        return Promise.resolve(cached.ip);
    }

    const tryEndpoint = (idx) => {
        if (idx >= DOH_ENDPOINTS.length) {
            return Promise.reject(new Error(`DoH resolution failed for ${hostname}`));
        }
        const endpoint = `${DOH_ENDPOINTS[idx]}?name=${encodeURIComponent(hostname)}&type=A`;
        return new Promise((resolve, reject) => {
            const req = https.get(endpoint, { headers: { Accept: 'application/dns-json' }, timeout: 4000 }, (res) => {
                if (res.statusCode >= 400) {
                    res.resume();
                    return reject(new Error(`DoH HTTP ${res.statusCode}`));
                }
                const chunks = [];
                let received = 0;
                let failed = false;
                res.on('data', (c) => {
                    if (failed) return;
                    received += c.length;
                    if (received > MAX_FETCH_BYTES) {
                        failed = true;
                        res.destroy();
                        req.destroy();
                        return reject(new Error(`DoH response exceeded ${MAX_FETCH_BYTES} byte limit`));
                    }
                    chunks.push(c);
                });
                res.on('end', () => {
                    if (failed) return;
                    try {
                        const parsed = JSON.parse(Buffer.concat(chunks).toString('utf8'));
                        const answer = (parsed.Answer || []).find((a) => a.type === 1 && a.data);
                        if (answer && answer.data) {
                            if (isBlockedIp(answer.data)) {
                                return reject(new Error(`Blocked non-public DoH address for ${hostname}: ${answer.data}`));
                            }
                            dnsCache.set(hostname, { ip: answer.data, ts: Date.now() });
                            return resolve(answer.data);
                        }
                        return reject(new Error('No A record in DoH response'));
                    } catch (err) {
                        return reject(err);
                    }
                });
                res.on('error', reject);
            });
            req.on('timeout', () => req.destroy(new Error('DoH timeout')));
            req.on('error', reject);
        }).catch(() => tryEndpoint(idx + 1));
    };

    return tryEndpoint(0);
}

/**
 * Custom lookup that prefers OS/container DNS and falls back to encrypted DoH when blocked or missing.
 */
function dohFallbackLookup(hostname, options, callback) {
    if (typeof options === 'function') {
        callback = options;
        options = {};
    }
    const wantAll = Boolean(options && options.all);
    dns.lookup(hostname, options, (err, address, family) => {
        const blockedSinkhole = wantAll
            ? (!err && Array.isArray(address) && address.length > 0 && address.every((a) => a.address === '0.0.0.0' || a.address === '::'))
            : (!err && (address === '0.0.0.0' || address === '::'));
        if (!err && !blockedSinkhole) {
            const hasPrivate = wantAll
                ? (Array.isArray(address) && address.some((a) => isBlockedIp(a.address)))
                : isBlockedIp(address);
            if (hasPrivate) {
                return callback(new Error(`Blocked non-public resolved IP for ${hostname}`));
            }
            return callback(null, address, family);
        }

        resolveOverDoH(hostname)
            .then((ip) => {
                if (isBlockedIp(ip)) return callback(new Error(`Blocked non-public DoH IP for ${hostname}`));
                return wantAll ? callback(null, [{ address: ip, family: 4 }]) : callback(null, ip, 4);
            })
            .catch((dohErr) => callback(err || dohErr));
    });
}

const httpAgent = new http.Agent({ keepAlive: true, lookup: dohFallbackLookup });
const httpsAgent = new https.Agent({ keepAlive: true, lookup: dohFallbackLookup, minVersion: 'TLSv1.2' });

/**
 * Rejects non-HTTPS external URLs, torrent/magnet schemes, and private/loopback/link-local/CGNAT/unspecified/IPv4-mapped hosts.
 */
function assertSafeHttpsUrl(rawUrl, allowLocalHttp = false) {
    const u = new URL(rawUrl);
    if (u.protocol === 'magnet:' || u.pathname.toLowerCase().endsWith('.torrent')) {
        throw new Error('Torrent and magnet links are strictly forbidden');
    }
    const bareHost = u.hostname.replace(/^\[|\]$/g, '').toLowerCase();
    const isLocalHost = bareHost === '127.0.0.1' || bareHost === 'localhost' || bareHost === '::1';
    if (allowLocalHttp && u.protocol === 'http:' && isLocalHost) return u;
    if (u.protocol !== 'https:') {
        throw new Error(`Insecure non-HTTPS upstream URL blocked: ${u.protocol}//${u.hostname}`);
    }
    if (isLocalHost || bareHost.endsWith('.localhost') || bareHost.endsWith('.local') || bareHost.endsWith('.internal')) {
        throw new Error(`Blocked local/internal upstream hostname: ${u.hostname}`);
    }
    if (net.isIP(bareHost) !== 0 && isBlockedIp(bareHost)) {
        throw new Error(`Blocked private/reserved upstream IP: ${u.hostname}`);
    }
    if (net.isIP(bareHost) === 0 && !bareHost.includes('.')) {
        throw new Error(`Blocked single-label internal hostname: ${u.hostname}`);
    }
    return u;
}

function isSameOriginUrl(candidateUrl, baseUrl) {
    try {
        const c = new URL(candidateUrl);
        const b = new URL(baseUrl);
        return c.protocol === 'https:' && b.protocol === 'https:' && c.origin === b.origin;
    } catch {
        return false;
    }
}

function stripCrossOriginHeaders(headers, fromUrl, toUrl) {
    if (!headers || typeof headers !== 'object') return {};
    try {
        if (new URL(fromUrl).origin === new URL(toUrl).origin) return headers;
    } catch {
        // Treat invalid URLs as cross-origin
    }
    const sensitive = new Set(['referer', 'origin', 'x-requested-with', 'authorization', 'cookie']);
    return Object.fromEntries(Object.entries(headers).filter(([k]) => !sensitive.has(k.toLowerCase())));
}

/**
 * Performs an HTTPS-only GET request with encrypted DoH DNS fallback and redirect following.
 */
function fetchHttpsUrl(targetUrl, headers = {}, redirectsLeft = 5, provider = null) {
    let u;
    try {
        u = assertSafeHttpsUrl(targetUrl);
    } catch (err) {
        return Promise.reject(err);
    }
    const vpnClient = require('./vpnClient');
    const agent = (provider ? vpnClient.getHttpsAgent(provider) : null) || httpsAgent;
    return new Promise((resolve, reject) => {
        const req = https.get(u.toString(), {
            agent,
            timeout: 15000,
            headers: {
                'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36',
                ...headers
            }
        }, (res) => {
            if (res.statusCode >= 300 && res.statusCode < 400 && res.headers.location) {
                res.resume();
                if (redirectsLeft <= 0) return reject(new Error('Too many redirects'));
                try {
                    const nextUrl = new URL(res.headers.location, u.toString()).toString();
                    assertSafeHttpsUrl(nextUrl);
                    const nextHeaders = stripCrossOriginHeaders(headers, u.toString(), nextUrl);
                    return fetchHttpsUrl(nextUrl, nextHeaders, redirectsLeft - 1, provider).then(resolve, reject);
                } catch (err) {
                    return reject(err);
                }
            }
            const declared = parseInt(res.headers['content-length'] || '0', 10);
            if (declared > MAX_FETCH_BYTES) {
                res.destroy();
                req.destroy();
                return reject(new Error(`Upstream response exceeds ${MAX_FETCH_BYTES} byte limit`));
            }
            const data = [];
            let received = 0;
            let failed = false;
            res.on('data', (chunk) => {
                if (failed) return;
                received += chunk.length;
                if (received > MAX_FETCH_BYTES) {
                    failed = true;
                    res.destroy();
                    req.destroy();
                    return reject(new Error(`Upstream response exceeded ${MAX_FETCH_BYTES} byte limit`));
                }
                data.push(chunk);
            });
            res.on('end', () => {
                if (failed) return;
                const buffer = Buffer.concat(data);
                resolve({ status: res.statusCode, headers: res.headers, body: buffer.toString('utf-8'), buffer });
            });
            res.on('error', reject);
        });
        req.on('timeout', () => req.destroy(new Error('Upstream HTTPS request timed out')));
        req.on('error', reject);
    });
}

function timingSafeEquals(a, b) {
    const bufA = Buffer.from(String(a || ''), 'utf8');
    const bufB = Buffer.from(String(b || ''), 'utf8');
    if (bufA.length === 0 || bufA.length !== bufB.length) return false;
    return crypto.timingSafeEqual(bufA, bufB);
}

const SIGNED_QUERY_KEYS = ['category', 'mediaId', 'u'];
function canonicalizeStreamQuery(query) {
    if (!query || typeof query !== 'object') return '';
    const params = [];
    for (const key of SIGNED_QUERY_KEYS) {
        const raw = query[key];
        if (raw === undefined || raw === null) continue;
        if (Array.isArray(raw)) return null;
        const val = String(raw);
        if (val !== '') params.push(`${key}=${encodeURIComponent(val)}`);
    }
    return params.join('&');
}

/**
 * Signs a stream path (and canonicalized category/u/mediaId query params) with HMAC-SHA256.
 */
function signStreamPath(pathOnly, expiresUnix, query = null) {
    const secret = process.env.CONSUMET_STREAM_SECRET || process.env.CONSUMET_PROXY_API_KEY || '';
    if (!secret) return '';
    const canon = canonicalizeStreamQuery(query);
    if (canon === null) return '';
    const payload = canon ? `${pathOnly}?${canon}:${expiresUnix}` : `${pathOnly}:${expiresUnix}`;
    return crypto.createHmac('sha256', secret).update(payload).digest('hex');
}

function verifyStreamSignature(req) {
    const q = (req && req.query) || {};
    const sig = q.sig;
    const exp = parseInt(q.exp, 10);
    if (!sig || !exp || Number.isNaN(exp) || Array.isArray(sig)) return false;
    if (Math.floor(Date.now() / 1000) > exp) return false;
    const expected = signStreamPath(req.path, exp, q);
    if (!expected) return false;
    return timingSafeEquals(sig, expected);
}

function createRateLimiter({ maxRequests = 10, windowMs = 60000, maxKeys = 500 } = {}) {
    const buckets = new BoundedMap(maxKeys, (v) => !v || Date.now() >= v.resetAt);
    return (req, res, next) => {
        const ip = String((req && (req.ip || (req.socket && req.socket.remoteAddress))) || 'unknown');
        const now = Date.now();
        let entry = buckets.get(ip);
        if (!entry || now >= entry.resetAt) {
            entry = { count: 0, resetAt: now + windowMs };
        }
        if (entry.count >= maxRequests) {
            const retrySec = Math.max(1, Math.ceil((entry.resetAt - now) / 1000));
            if (typeof res.setHeader === 'function') res.setHeader('Retry-After', String(retrySec));
            return res.status(429).json({ error: 'Too many requests' });
        }
        entry.count += 1;
        buckets.set(ip, entry);
        return next();
    };
}

/**
 * Express middleware enforcing X-Proxy-Api-Key or signed stream tokens.
 * Fails closed (503) when CONSUMET_PROXY_API_KEY is unset unless CONSUMET_PROXY_ALLOW_UNAUTHENTICATED=true.
 */
function authMiddleware(req, res, next) {
    if (req.path === '/health') return next();
    const corsHeader = res && typeof res.getHeader === 'function' ? res.getHeader('access-control-allow-origin') : '';
    if (req.method === 'OPTIONS' && (process.env.CORS_ALLOWED_ORIGINS || corsHeader)) {
        return next();
    }
    const configuredKey = process.env.CONSUMET_PROXY_API_KEY || '';
    if (!configuredKey) {
        if (String(process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED || '').toLowerCase() === 'true') return next();
        return res.status(503).json({ error: 'Service unavailable: CONSUMET_PROXY_API_KEY is not configured' });
    }

    const headerKey = req.get('x-proxy-api-key') || (req.get('authorization') || '').replace(/^Bearer\s+/i, '');
    if (timingSafeEquals(headerKey, configuredKey)) return next();
    if (verifyStreamSignature(req)) return next();

    return res.status(401).json({ error: 'Unauthorized: missing or invalid proxy API key or stream signature' });
}

module.exports = {
    BoundedMap,
    MAX_FETCH_BYTES,
    httpAgent,
    httpsAgent,
    dohFallbackLookup,
    isBlockedIp,
    isValidHostHeader,
    normalizeBaseUrl,
    getSafeBaseUrl,
    assertSafeHttpsUrl,
    isSameOriginUrl,
    stripCrossOriginHeaders,
    fetchHttpsUrl,
    signStreamPath,
    verifyStreamSignature,
    createRateLimiter,
    authMiddleware
};
