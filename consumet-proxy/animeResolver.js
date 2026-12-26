const crypto = require('crypto');
const https = require('https');
const { URL } = require('url');
const { BoundedMap, httpsAgent, assertSafeHttpsUrl, stripCrossOriginHeaders } = require('./security');
const vpnClient = require('./vpnClient');

const MAX_REDIRECTS = 5;
const MAX_FETCH_BYTES = 16 * 1024 * 1024;
const MAX_SEGMENT_BYTES = 64 * 1024 * 1024;

const episodeCache = new BoundedMap(500, (v) => !v || Date.now() - v.fetchedAt >= 4 * 3600 * 1000);
const animeInfoCache = new BoundedMap(500);
const trendingCache = new BoundedMap(200, (v) => !v || Date.now() - v.ts >= 30 * 60 * 1000);

// Naruto Kai Volume to Episode mapping (Vol 1-27: Naruto 1335, Vol 28-72: Shippuden 600)
const NARUTO_KAI_STARTS = [1, 6, 11, 16, 21, 26, 31, 37, 42, 46, 51, 56, 61, 67, 72, 77, 82, 87, 92, 97, 102, 107, 112, 118, 123, 128, 133];
const NARUTO_KAI_MAP = {};
NARUTO_KAI_STARTS.forEach((epNum, idx) => { NARUTO_KAI_MAP[idx + 1] = { anime: 'naruto-1335', epNum }; });
for (let v = 28; v <= 72; v++) {
    const epNum = Math.min(500, Math.max(1, Math.round((v - 28) * (479 / 44)) + 1));
    NARUTO_KAI_MAP[v] = { anime: 'naruto-shippuden-600', epNum: epNum };
}

// Bleach Kai Volume to Episode mapping (36 volumes across canon episodes)
const BLEACH_CANON_STARTS = [
    1, 4, 8, 11, 14, 17, 19, 20,
    21, 25, 30, 35, 40, 45, 50, 53, 56, 59, 61, 62, 63,
    110, 115, 120, 125, 138, 145, 150, 160, 190, 200, 215, 270, 290, 305,
    343
];
const BLEACH_KAI_MAP = {};
for (let v = 1; v <= 36; v++) {
    const epNum = BLEACH_CANON_STARTS[v - 1] || Math.min(366, v * 8);
    BLEACH_KAI_MAP[v] = { anime: 'bleach-1369', epNum: epNum };
}

function fetchUrl(targetUrl, headers = {}, retriesLeft = 2, provider = 'hianime', redirectsLeft = MAX_REDIRECTS) {
    return new Promise((resolve, reject) => {
        let u;
        try {
            u = assertSafeHttpsUrl(targetUrl);
        } catch (err) {
            return reject(err);
        }
        let settled = false;
        const resolveOnce = (val) => {
            if (settled) return;
            settled = true;
            resolve(val);
        };
        const rejectOnce = (err) => {
            if (settled) return;
            settled = true;
            reject(err);
        };
        const scheduleRetry = (err, delayMs = 600) => {
            if (settled) return;
            settled = true;
            if (retriesLeft > 0) {
                setTimeout(() => {
                    fetchUrl(targetUrl, headers, retriesLeft - 1, provider, redirectsLeft).then(resolve, reject);
                }, delayMs);
                return;
            }
            reject(err);
        };

        const agent = vpnClient.getHttpsAgent(provider) || httpsAgent;
        const req = https.get(u.toString(), {
            agent,
            timeout: 20000,
            headers: {
                'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36',
                ...headers
            }
        }, (res) => {
            if (res.statusCode >= 300 && res.statusCode < 400 && res.headers.location) {
                res.resume();
                if (redirectsLeft <= 0) return rejectOnce(new Error('Too many redirects'));
                try {
                    const nextUrl = new URL(res.headers.location, u.toString()).toString();
                    const nextParsed = new URL(nextUrl);
                    if (u.protocol === 'https:' && nextParsed.protocol === 'http:' && vpnClient.isUncertainProvider(provider)) {
                        return rejectOnce(new Error(`Blocked insecure HTTP downgrade redirect for provider ${provider}`));
                    }
                    assertSafeHttpsUrl(nextUrl);
                    const nextHeaders = stripCrossOriginHeaders(headers, u.toString(), nextUrl);
                    settled = true;
                    return fetchUrl(nextUrl, nextHeaders, retriesLeft, provider, redirectsLeft - 1).then(resolve, reject);
                } catch (err) {
                    return rejectOnce(err);
                }
            }
            const data = [];
            let received = 0;
            res.on('data', (chunk) => {
                if (settled) return;
                received += chunk.length;
                if (received > MAX_FETCH_BYTES) {
                    res.destroy();
                    req.destroy();
                    return rejectOnce(new Error(`Upstream response exceeded ${MAX_FETCH_BYTES} byte limit`));
                }
                data.push(chunk);
            });
            res.on('end', () => {
                if (settled) return;
                if ((res.statusCode === 429 || res.statusCode >= 500) && retriesLeft > 0) {
                    const retrySec = res.statusCode === 429
                        ? Math.min(15, Math.max(2, parseInt(res.headers['retry-after'] || '5', 10) || 5))
                        : 1;
                    return scheduleRetry(new Error(`Upstream HTTP ${res.statusCode}`), retrySec * 1000);
                }
                const buf = Buffer.concat(data);
                resolveOnce({
                    status: res.statusCode,
                    headers: res.headers,
                    body: buf.toString('utf-8'),
                    buffer: buf
                });
            });
            res.on('error', (err) => scheduleRetry(err));
        });
        req.on('timeout', () => req.destroy(new Error('Request timeout')));
        req.on('error', (err) => scheduleRetry(err));
    });
}

function normalizeSkipRange(range) {
    if (!range || typeof range !== 'object') return null;
    const start = Number(range.start);
    const end = Number(range.end);
    if (!Number.isFinite(start) || !Number.isFinite(end)) return null;
    if (start < 0 || end <= start || (end - start) < 3) return null;
    return { start, end };
}

function extractSkipSegments(payload) {
    if (!payload || typeof payload !== 'object') {
        return { intro: null, outro: null };
    }
    const skip = payload.skip && typeof payload.skip === 'object' ? payload.skip : null;
    return {
        intro: normalizeSkipRange(payload.intro) || normalizeSkipRange(skip?.intro),
        outro: normalizeSkipRange(payload.outro) || normalizeSkipRange(skip?.outro)
    };
}

function deobfuscate(blob) {
    const key = Buffer.from('otaku-embed-v1');
    const raw = Buffer.from(blob, 'base64');
    const out = Buffer.alloc(raw.length);
    for (let i = 0; i < raw.length; i++) {
        out[i] = raw[i] ^ key[i % key.length];
    }
    return out.toString('utf-8');
}

const infoInFlight = new Map();
async function getAnimeInfo(animeId) {
    if (animeInfoCache.has(animeId)) return animeInfoCache.get(animeId);
    if (infoInFlight.has(animeId)) return infoInFlight.get(animeId);
    const rawId = String(animeId || '').split('-').pop();
    if (!/^\d+$/.test(rawId)) {
        return Promise.reject(new Error(`Invalid anime ID: ${animeId}`));
    }
    const p = (async () => {
        let listData = null;
        for (let attempt = 0; attempt < 3; attempt++) {
            try {
                if (attempt > 0) await new Promise(r => setTimeout(r, 800 * attempt));
                const resp = await fetchUrl(`https://hianime.fm/api/theme/episode/list/${encodeURIComponent(rawId)}`);
                if (resp.status >= 400) throw new Error(`Upstream HTTP ${resp.status}`);
                listData = JSON.parse(resp.body);
                break;
            } catch (e) {
                if (attempt === 2) throw e;
            }
        }
        const epHtml = (listData && listData.html) || '';
        const episodes = [];
        const epRegex = /data-number="(\d+)"[^>]*data-id="(\d+)"/g;
        let epMatch;
        while ((epMatch = epRegex.exec(epHtml)) !== null) {
            episodes.push({
                id: epMatch[2],
                number: parseInt(epMatch[1], 10),
                title: `Episode ${epMatch[1]}`
            });
        }
        animeInfoCache.set(animeId, episodes);
        return episodes;
    })().finally(() => {
        infoInFlight.delete(animeId);
    });
    infoInFlight.set(animeId, p);
    return p;
}

async function computePlaylistDuration(m3u8Url, referer) {
    try {
        const res = await fetchUrl(m3u8Url, { 'Referer': referer });
        if (res.status >= 400) return null;
        let body = res.body || '';
        let base = m3u8Url;
        if (!body.includes('#EXTINF:')) {
            const firstVariant = body.split('\n').map(l => l.trim()).find(l => l && !l.startsWith('#'));
            if (!firstVariant) return null;
            base = new URL(firstVariant, m3u8Url).toString();
            const varRes = await fetchUrl(base, { 'Referer': referer });
            if (varRes.status >= 400) return null;
            body = varRes.body || '';
        }
        let total = 0;
        for (const m of body.matchAll(/#EXTINF:\s*([\d.]+)/g)) {
            total += parseFloat(m[1]);
        }
        return total > 0 ? Math.round(total) : null;
    } catch {
        return null;
    }
}

async function resolveEpisodeStream(episodeId, category = 'sub') {
    const safeEpId = String(episodeId || '').trim();
    if (!/^[a-zA-Z0-9_-]+$/.test(safeEpId)) {
        throw new Error(`Invalid episode ID: ${episodeId}`);
    }
    const cat = category === 'dub' ? 'dub' : 'sub';
    const cacheKey = `${safeEpId}:${cat}`;
    const existing = episodeCache.get(cacheKey);
    if (existing && (Date.now() - existing.fetchedAt < 4 * 3600 * 1000)) {
        return existing;
    }

    const srvResp = await fetchUrl(`https://hianime.fm/api/theme/episode/servers?episodeId=${encodeURIComponent(safeEpId)}`);
    if (srvResp.status >= 400) throw new Error(`Upstream server list HTTP ${srvResp.status}`);
    const srvData = JSON.parse(srvResp.body);
    const srvHtml = srvData.html || '';
    const hasDub = /data-type="dub"/i.test(srvHtml);

    const hashes = [];
    const preferredServer = cat === 'dub' ? 'HD-1' : 'ZokoAnime';
    const prefRe = new RegExp(`data-type="${cat}"[^>]*data-server-name="${preferredServer}"[^>]*data-hash="([^"]+)"`);
    const prefMatch = srvHtml.match(prefRe);
    if (prefMatch) hashes.push(prefMatch[1]);
    const allRe = new RegExp(`data-type="${cat}"[^>]*data-hash="([^"]+)"`, 'g');
    for (const m of srvHtml.matchAll(allRe)) {
        if (!hashes.includes(m[1])) hashes.push(m[1]);
    }
    if (hashes.length === 0) {
        for (const m of srvHtml.matchAll(/data-hash="([^"]+)"/g)) {
            if (!hashes.includes(m[1])) hashes.push(m[1]);
        }
    }

    if (hashes.length === 0) {
        throw new Error('No video server found for episode');
    }

    let embedUrl = '';
    let streamData = null;
    for (const h of hashes) {
        try {
            const candidateEmbed = Buffer.from(h, 'base64').toString('utf-8');
            let candidateUrl;
            try {
                candidateUrl = assertSafeHttpsUrl(candidateEmbed);
            } catch {
                continue;
            }
            const candidateHost = candidateUrl.hostname.toLowerCase();
            if (candidateHost === 'megaplay.buzz' || candidateHost.endsWith('.megaplay.buzz')) {
                const mpResp = await fetchUrl(candidateUrl.toString(), { 'Referer': 'https://hianime.fm/' });
                if (mpResp.status >= 400) continue;
                const idMatch = mpResp.body.match(/data-id="(\d+)"/);
                if (!idMatch) continue;
                const srcResp = await fetchUrl(`https://megaplay.buzz/stream/getSources?id=${encodeURIComponent(idMatch[1])}`, {
                    'Referer': candidateUrl.toString(),
                    'X-Requested-With': 'XMLHttpRequest'
                });
                if (srcResp.status >= 400) continue;
                const srcJson = JSON.parse(srcResp.body);
                let fileUrl = srcJson.sources?.[0]?.file || srcJson.sources?.[0]?.url || null;
                if (!fileUrl && srcJson.enc) {
                    const key = Buffer.alloc(32);
                    Buffer.from('i?LMTAx0Q6,:}50U').copy(key, 0, 0, 16);
                    const iv = Buffer.alloc(16);
                    Buffer.from("W0;27ToaUpl_P%'c").copy(iv, 0, 0, 16);
                    let b64 = srcJson.enc.replace(/-/g, '+').replace(/_/g, '/');
                    while (b64.length % 4) b64 += '=';
                    const dec = crypto.createDecipheriv('aes-256-cbc', key, iv);
                    const decObj = JSON.parse(Buffer.concat([dec.update(Buffer.from(b64, 'base64')), dec.final()]).toString('utf8'));
                    fileUrl = decObj.file;
                }
                if (fileUrl) {
                    const skips = extractSkipSegments(srcJson);
                    embedUrl = 'https://megaplay.buzz/';
                    streamData = {
                        src: fileUrl,
                        intro: skips.intro,
                        outro: skips.outro,
                        subtitles: (srcJson.tracks || [])
                            .filter(t => t.kind === 'captions' && t.file)
                            .map(t => ({ src: t.file, label: t.label || 'English' }))
                    };
                    break;
                }
                continue;
            }
            const embedRes = await fetchUrl(candidateUrl.toString(), { 'Referer': 'https://hianime.fm/' });
            if (embedRes.status >= 400) continue;
            const blobMatch = embedRes.body.match(/window\.__P\s*=\s*"([^"]+)"/);
            if (!blobMatch) continue;
            const parsed = JSON.parse(deobfuscate(blobMatch[1]));
            const src = parsed.src || (parsed.sources && parsed.sources[0] ? (parsed.sources[0].file || parsed.sources[0].url) : null);
            if (src) {
                embedUrl = candidateEmbed;
                streamData = parsed;
                break;
            }
        } catch {
            // Try next mirror hash
        }
    }

    if (!streamData) {
        throw new Error('Failed to extract stream payload');
    }

    const upstreamM3u8 = streamData.src || (streamData.sources && streamData.sources[0] ? (streamData.sources[0].file || streamData.sources[0].url) : null);

    if (!upstreamM3u8) {
        throw new Error('Stream M3U8 source not found');
    }

    const durationSeconds = await computePlaylistDuration(upstreamM3u8, embedUrl);
    const skips = extractSkipSegments(streamData);
    const entry = {
        upstreamM3u8,
        referer: embedUrl,
        segments: new BoundedMap(5000),
        segIds: new BoundedMap(5000),
        subtitles: (streamData.subtitles || []).map(s => ({ url: s.src, lang: s.label || s.lang })),
        intro: skips.intro,
        outro: skips.outro,
        hasDub,
        durationSeconds,
        fetchedAt: Date.now()
    };
    episodeCache.set(cacheKey, entry);
    return entry;
}

async function resolveKaiVolume(map, volumeNumber) {
    const mapping = map[volumeNumber];
    if (!mapping) throw new Error(`Volume ${volumeNumber} not mapped`);
    const episodes = await getAnimeInfo(mapping.anime);
    const target = episodes.find(e => e.number === mapping.epNum) || episodes[0];
    if (!target) throw new Error(`Episode ${mapping.epNum} not found in ${mapping.anime}`);
    return { episodeId: target.id, anime: mapping.anime, epNum: target.number };
}

function fetchSegmentBuffer(segUrl, referer, retriesLeft = 3, provider = 'hianime', redirectsLeft = MAX_REDIRECTS) {
    return new Promise((resolve, reject) => {
        let u;
        try {
            u = assertSafeHttpsUrl(segUrl);
        } catch (err) {
            return reject(err);
        }
        let settled = false;
        const rejectOnce = (err) => {
            if (settled) return;
            settled = true;
            reject(err);
        };
        const retryOrFail = (err) => {
            if (settled) return;
            settled = true;
            if (retriesLeft > 0) {
                const delay = 300 * (4 - retriesLeft);
                return setTimeout(() => fetchSegmentBuffer(segUrl, referer, retriesLeft - 1, provider, redirectsLeft).then(resolve, reject), delay);
            }
            reject(err);
        };
        const agent = vpnClient.getHttpsAgent(provider) || httpsAgent;
        let origin = '';
        try { origin = referer ? new URL(referer).origin : ''; } catch (_) {}
        const reqHeaders = {
            'Referer': referer || '',
            'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36'
        };
        if (origin) reqHeaders['Origin'] = origin;
        const upstreamReq = https.get(u.toString(), {
            agent,
            timeout: 15000,
            headers: reqHeaders
        }, (upstreamRes) => {
            const code = upstreamRes.statusCode || 502;
            if (code >= 300 && code < 400 && upstreamRes.headers.location) {
                upstreamRes.resume();
                if (redirectsLeft <= 0) return rejectOnce(new Error('Too many segment redirects'));
                try {
                    const nextUrl = new URL(upstreamRes.headers.location, u.toString()).toString();
                    const nextParsed = new URL(nextUrl);
                    if (u.protocol === 'https:' && nextParsed.protocol === 'http:' && vpnClient.isUncertainProvider(provider)) {
                        return rejectOnce(new Error(`Blocked insecure HTTP downgrade redirect for provider ${provider}`));
                    }
                    assertSafeHttpsUrl(nextUrl);
                    const nextReferer = (() => {
                        try { return new URL(u.toString()).origin === new URL(nextUrl).origin ? referer : ''; }
                        catch { return ''; }
                    })();
                    settled = true;
                    return fetchSegmentBuffer(nextUrl, nextReferer, retriesLeft, provider, redirectsLeft - 1).then(resolve, reject);
                } catch (err) {
                    return rejectOnce(err);
                }
            }
            if (code === 408 || code === 429 || code >= 500) {
                upstreamRes.resume();
                return retryOrFail(new Error(`Upstream HTTP ${code}`));
            }
            const declaredLength = parseInt(upstreamRes.headers['content-length'] || '0', 10);
            if (declaredLength > MAX_SEGMENT_BYTES) {
                upstreamRes.destroy();
                upstreamReq.destroy();
                return rejectOnce(new Error(`Segment exceeds ${MAX_SEGMENT_BYTES} byte limit`));
            }
            const chunks = [];
            let received = 0;
            upstreamRes.on('data', (c) => {
                if (settled) return;
                received += c.length;
                if (received > MAX_SEGMENT_BYTES) {
                    upstreamRes.destroy();
                    upstreamReq.destroy();
                    return rejectOnce(new Error(`Segment exceeded ${MAX_SEGMENT_BYTES} byte limit`));
                }
                chunks.push(c);
            });
            upstreamRes.on('end', () => {
                if (settled) return;
                const expected = declaredLength;
                if (expected > 0 && received < expected) {
                    return retryOrFail(new Error(`Incomplete segment ${received}/${expected}`));
                }
                settled = true;
                resolve({ status: code, body: Buffer.concat(chunks) });
            });
            upstreamRes.on('error', retryOrFail);
        });
        upstreamReq.on('timeout', () => upstreamReq.destroy(new Error('Segment timeout')));
        upstreamReq.on('error', retryOrFail);
    });
}

module.exports = {
    NARUTO_KAI_MAP,
    BLEACH_KAI_MAP,
    episodeCache,
    animeInfoCache,
    trendingCache,
    fetchUrl,
    getAnimeInfo,
    resolveEpisodeStream,
    resolveKaiVolume,
    fetchSegmentBuffer,
    normalizeSkipRange,
    extractSkipSegments
};
