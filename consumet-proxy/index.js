const express = require('express');
const {
    authMiddleware,
    assertSafeHttpsUrl,
    isSameOriginUrl,
    getSafeBaseUrl,
    signStreamPath,
    createRateLimiter,
    httpAgent,
    httpsAgent
} = require('./security');
const vpnClient = require('./vpnClient');
const createMoviesRouter = require('./moviesRoutes');
const { createCloudStreamRouter } = require('./providers/cloudstreamRegistry');
const {
    NARUTO_KAI_MAP,
    BLEACH_KAI_MAP,
    trendingCache,
    fetchUrl,
    getAnimeInfo,
    resolveEpisodeStream,
    resolveKaiVolume,
    fetchSegmentBuffer
} = require('./animeResolver');
const { rewritePlaylist } = require('./hlsProxy');

const app = express();
app.disable('x-powered-by');
app.use(authMiddleware);
const PORT = process.env.PORT || 3000;
const vpnStartLimiter = createRateLimiter({ maxRequests: 10, windowMs: 60000 });
const SAFE_ID_RE = /^[a-zA-Z0-9_-]+$/;
const FEED_PATHS = {
    'trending': 'home',
    'top-airing': 'top-airing',
    'most-popular': 'most-popular',
    'most-favorite': 'most-favorite'
};
function resolveFeedPath(feed) {
    const key = String(feed || 'top-airing').toLowerCase();
    return Object.hasOwn(FEED_PATHS, key) ? FEED_PATHS[key] : 'top-airing';
}
app.use('/movies', createMoviesRouter(PORT));
app.use('/cs', createCloudStreamRouter());

// Health check
app.get('/health', (req, res) => {
    res.json({ status: 'ok', uptime: process.uptime(), providers: ['hianime', 'animekai', 'zoro'], vpnMode: vpnClient.getVpnConfig().mode });
});

// VPN status & on-demand start
app.get('/vpn/status', async (req, res) => {
    try {
        res.json(await vpnClient.getVpnStatus());
    } catch (err) {
        res.status(500).json({ error: err.message });
    }
});

app.post('/vpn/start', vpnStartLimiter, async (req, res) => {
    try {
        await vpnClient.ensureVpnStarted('hianime');
        res.json(await vpnClient.getVpnStatus());
    } catch (err) {
        res.status(502).json({ error: err.message });
    }
});

// Ensure VPN is started on-demand for all uncertain anime scraping/streaming routes
app.use('/anime/:provider', async (req, res, next) => {
    if (req.method === 'OPTIONS') return next();
    try {
        await vpnClient.ensureVpnStarted(req.params.provider);
        next();
    } catch (err) {
        res.status(502).json({ error: `VPN startup failed: ${err.message}` });
    }
});

// Search
app.get('/anime/:provider/search/:query', async (req, res) => {
    const { query } = req.params;
    try {
        const resp = await fetchUrl(`https://hianime.fm/search?keyword=${encodeURIComponent(query)}`);
        if (resp.status >= 400) return res.status(resp.status).json({ error: `Upstream HTTP ${resp.status}` });
        const html = resp.body;
        const shows = [];
        const regex = /<h3 class="film-name">\s*<a href="[^"]*\/([^"\/]+)"\s*title="([^"]+)"/g;
        let match;
        while ((match = regex.exec(html)) !== null && shows.length < 20) {
            shows.push({
                id: match[1],
                title: match[2]
            });
        }
        res.json({ results: shows });
    } catch (err) {
        res.status(500).json({ error: err.message });
    }
});

// Anime Info
app.get('/anime/:provider/info/:id', async (req, res) => {
    const { id } = req.params;
    if (!SAFE_ID_RE.test(id)) return res.status(400).json({ error: 'Invalid anime ID' });
    try {
        const episodes = await getAnimeInfo(id);
        const safeTitle = id.replace(/-\d+$/, '').replace(/-/g, ' ');
        const capTitle = safeTitle.charAt(0).toUpperCase() + safeTitle.slice(1);

        res.json({
            id: id,
            title: capTitle,
            description: 'Streamed via HiAnime / Consumet HLS Gateway',
            totalEpisodes: episodes.length,
            episodes: episodes
        });
    } catch (err) {
        res.status(500).json({ error: err.message });
    }
});

// Watch / Stream resolution
app.get('/anime/:provider/watch/:episodeId', async (req, res) => {
    const { episodeId, provider } = req.params;
    if (!SAFE_ID_RE.test(episodeId)) return res.status(400).json({ error: 'Invalid episode ID' });
    const cat = req.query.category === 'dub' ? 'dub' : 'sub';
    try {
        const entry = await resolveEpisodeStream(episodeId, cat);
        const baseUrl = getSafeBaseUrl(req, PORT);
        const exp = Math.floor(Date.now() / 1000) + 6 * 3600;
        const encProv = encodeURIComponent(provider);
        const encEp = encodeURIComponent(episodeId);
        const signUrl = (pathPart, targetCategory = cat) => {
            const sig = signStreamPath(pathPart, exp, { category: targetCategory });
            return `${baseUrl}${pathPart}?category=${encodeURIComponent(targetCategory)}${sig ? `&exp=${exp}&sig=${sig}` : ''}`;
        };
        const masterPath = `/anime/${encProv}/stream/${encEp}/master.m3u8`;
        const streamUrl = signUrl(masterPath, cat);

        res.json({
            sources: [
                {
                    url: streamUrl,
                    isM3U8: true,
                    quality: 'default'
                }
            ],
            dubUrl: entry.hasDub ? signUrl(masterPath, 'dub') : null,
            durationSeconds: entry.durationSeconds || null,
            intro: entry.intro || null,
            outro: entry.outro || null,
            subtitles: (entry.subtitles || []).map((s, idx) => ({
                url: signUrl(`/anime/${encProv}/stream/${encEp}/sub_${idx}.vtt`, cat),
                lang: s.lang
            }))
        });
    } catch (err) {
        res.status(500).json({ error: err.message });
    }
});

// Naruto Kai on-demand stream
app.get('/anime/narutokai/stream/:volumeNumber/master.m3u8', async (req, res) => {
    try {
        const vol = parseInt(req.params.volumeNumber, 10);
        const { episodeId } = await resolveKaiVolume(NARUTO_KAI_MAP, vol);
        const entry = await resolveEpisodeStream(episodeId);
        const resp = await fetchUrl(entry.upstreamM3u8, { 'Referer': entry.referer }, 2, 'hianime');
        if (resp.status >= 400) return res.status(resp.status).send(`Upstream HTTP ${resp.status}`);
        const baseUrl = getSafeBaseUrl(req, PORT);
        const rewritten = rewritePlaylist(resp.body, entry.upstreamM3u8, episodeId, 'hianime', baseUrl, entry);

        res.setHeader('Content-Type', 'application/vnd.apple.mpegurl');
        res.setHeader('Access-Control-Allow-Origin', '*');
        res.send(rewritten);
    } catch (err) {
        res.status(502).send('Error fetching Naruto Kai stream: ' + err.message);
    }
});

// Bleach Kai on-demand stream
app.get('/anime/bleachkai/stream/:volumeNumber/master.m3u8', async (req, res) => {
    try {
        const vol = parseInt(req.params.volumeNumber, 10);
        const { episodeId } = await resolveKaiVolume(BLEACH_KAI_MAP, vol);
        const entry = await resolveEpisodeStream(episodeId);
        const resp = await fetchUrl(entry.upstreamM3u8, { 'Referer': entry.referer }, 2, 'hianime');
        if (resp.status >= 400) return res.status(resp.status).send(`Upstream HTTP ${resp.status}`);
        const baseUrl = getSafeBaseUrl(req, PORT);
        const rewritten = rewritePlaylist(resp.body, entry.upstreamM3u8, episodeId, 'hianime', baseUrl, entry);

        res.setHeader('Content-Type', 'application/vnd.apple.mpegurl');
        res.setHeader('Access-Control-Allow-Origin', '*');
        res.send(rewritten);
    } catch (err) {
        res.status(502).send('Error fetching Bleach Kai stream: ' + err.message);
    }
});

// Trending / Top-Airing / Popular feed endpoint
app.get('/anime/:provider/trending', async (req, res) => {
    const feed = String(req.query.feed || 'top-airing').toLowerCase();
    const limit = Math.max(1, Math.min(40, parseInt(req.query.limit || '10', 10) || 10));
    const targetPath = resolveFeedPath(feed);
    const cacheKey = `${targetPath}:${limit}`;
    const cached = trendingCache.get(cacheKey);
    if (cached && Date.now() - cached.ts < 30 * 60 * 1000) {
        return res.json(cached.payload);
    }

    try {
        const resp = await fetchUrl(`https://hianime.fm/${targetPath}`);
        if (resp.status >= 400) return res.status(resp.status).json({ error: `Upstream HTTP ${resp.status}`, feed, slugs: [] });
        const html = resp.body || '';
        const slugs = [];
        const seen = new Set();
        for (const m of html.matchAll(/href="https:\/\/hianime\.(?:fm|at)\/([a-z0-9-]+-\d+)"/g)) {
            const slug = m[1];
            if (!seen.has(slug)) {
                seen.add(slug);
                slugs.push(slug);
                if (slugs.length >= limit) break;
            }
        }
        const payload = { feed, slugs };
        trendingCache.set(cacheKey, { ts: Date.now(), payload });
        res.json(payload);
    } catch (err) {
        res.status(502).json({ error: err.message, feed, slugs: [] });
    }
});

// Master playlist proxy by episodeId
app.get('/anime/:provider/stream/:episodeId/master.m3u8', async (req, res) => {
    const { episodeId, provider } = req.params;
    if (!SAFE_ID_RE.test(episodeId)) return res.status(400).send('Invalid episode ID');
    const cat = req.query.category === 'dub' ? 'dub' : 'sub';
    try {
        const entry = await resolveEpisodeStream(episodeId, cat);
        const resp = await fetchUrl(entry.upstreamM3u8, { 'Referer': entry.referer }, 2, provider);
        if (resp.status >= 400) return res.status(resp.status).send(`Upstream HTTP ${resp.status}`);
        const baseUrl = getSafeBaseUrl(req, PORT);
        const rewritten = rewritePlaylist(resp.body, entry.upstreamM3u8, episodeId, provider, baseUrl, entry, cat);

        res.setHeader('Content-Type', 'application/vnd.apple.mpegurl');
        res.setHeader('Access-Control-Allow-Origin', '*');
        res.send(rewritten);
    } catch (err) {
        res.status(502).send('Error fetching master playlist: ' + err.message);
    }
});

// Variant playlist proxy by episodeId
app.get('/anime/:provider/stream/:episodeId/variant.m3u8', async (req, res) => {
    const { episodeId, provider } = req.params;
    if (!SAFE_ID_RE.test(episodeId)) return res.status(400).send('Invalid episode ID');
    const cat = req.query.category === 'dub' ? 'dub' : 'sub';
    const variantUrl = String(req.query.u || '').trim();
    if (!variantUrl) return res.status(400).send('Missing variant URL parameter');

    let safeVariantUrl;
    try {
        safeVariantUrl = assertSafeHttpsUrl(variantUrl).toString();
    } catch (err) {
        return res.status(400).send(`Invalid or blocked variant URL: ${err.message}`);
    }

    try {
        const entry = await resolveEpisodeStream(episodeId, cat);
        if (!isSameOriginUrl(safeVariantUrl, entry.upstreamM3u8)) {
            return res.status(403).send('Variant URL origin does not match master playlist');
        }
        const resp = await fetchUrl(safeVariantUrl, { 'Referer': entry.referer }, 2, provider);
        if (resp.status >= 400) return res.status(resp.status).send(`Upstream HTTP ${resp.status}`);
        const baseUrl = getSafeBaseUrl(req, PORT);
        const rewritten = rewritePlaylist(resp.body, safeVariantUrl, episodeId, provider, baseUrl, entry, cat);

        res.setHeader('Content-Type', 'application/vnd.apple.mpegurl');
        res.setHeader('Access-Control-Allow-Origin', '*');
        res.send(rewritten);
    } catch (err) {
        res.status(502).send('Error fetching variant playlist: ' + err.message);
    }
});

// Chunk segment streaming proxy (buffers complete segment with retries to prevent truncated TS streams)
app.get('/anime/:provider/stream/:episodeId/seg_:id.ts', async (req, res) => {
    const { episodeId, provider } = req.params;
    if (!SAFE_ID_RE.test(episodeId)) return res.status(400).send('Invalid episode ID');
    const cat = req.query.category === 'dub' ? 'dub' : 'sub';
    let clientClosed = false;
    req.on('close', () => { clientClosed = true; });
    try {
        const entry = await resolveEpisodeStream(episodeId, cat);
        const id = parseInt(req.params.id, 10);
        const segUrl = entry.segments ? entry.segments.get(id) : null;
        if (!segUrl) return res.status(404).send('Segment not found');
        const { status, body } = await fetchSegmentBuffer(segUrl, entry.referer, 3, provider);
        if (clientClosed || res.writableEnded || res.destroyed) return;
        if (status >= 400) return res.status(status).send(`Upstream HTTP ${status}`);
        res.writeHead(status, {
            'Content-Type': 'video/mp2t',
            'Content-Length': body.length,
            'Access-Control-Allow-Origin': '*',
            'Cache-Control': 'public, max-age=3600'
        });
        res.end(body);
    } catch (err) {
        if (!clientClosed && !res.headersSent) res.status(502).send(err.message);
    }
});

app.get('/anime/:provider/stream/:episodeId/sub_:idx.vtt', async (req, res) => {
    const { episodeId, idx, provider } = req.params;
    if (!SAFE_ID_RE.test(episodeId)) return res.status(400).send('Invalid episode ID');
    const cat = req.query.category === 'dub' ? 'dub' : 'sub';
    const subIdx = parseInt(idx, 10);
    try {
        let entry = await resolveEpisodeStream(episodeId, cat);
        let sub = (entry.subtitles || [])[subIdx];
        if (!sub || !sub.url) {
            entry = await resolveEpisodeStream(episodeId, cat === 'dub' ? 'sub' : 'dub');
            sub = (entry.subtitles || [])[subIdx];
        }
        if (!sub || !sub.url) {
            return res.status(404).send('Subtitle not found');
        }

        const resp = await fetchUrl(sub.url, { 'Referer': entry.referer }, 2, provider);
        if (resp.status >= 400) return res.status(resp.status).send(`Upstream HTTP ${resp.status}`);
        res.setHeader('Content-Type', 'text/vtt; charset=utf-8');
        res.setHeader('Access-Control-Allow-Origin', '*');
        res.setHeader('Cache-Control', 'public, max-age=3600');
        res.send(resp.body);
    } catch (err) {
        if (!res.headersSent) res.status(502).send(err.message);
    }
});

// Final JSON error handler
app.use((err, req, res, _next) => {
    if (res.headersSent) return;
    const status = err && Number.isInteger(err.status) && err.status >= 400 && err.status < 600
        ? err.status
        : 500;
    res.status(status).json({ error: (err && err.message) || 'Internal Server Error' });
});

const HOST = process.env.HOST || '127.0.0.1';
if (require.main === module) {
    const server = app.listen(PORT, HOST, () => {
        console.log(`Consumet-Proxy listening on ${HOST}:${PORT}`);
    });
    let shuttingDown = false;
    const shutdown = (signal) => {
        if (shuttingDown) return;
        shuttingDown = true;
        console.log(`Received ${signal}, shutting down gracefully...`);
        server.close(() => process.exit(0));
        httpAgent.destroy();
        httpsAgent.destroy();
        if (typeof vpnClient.destroyAgents === 'function') vpnClient.destroyAgents();
        setTimeout(() => process.exit(1), 10000).unref();
    };
    process.on('SIGTERM', () => shutdown('SIGTERM'));
    process.on('SIGINT', () => shutdown('SIGINT'));
}

module.exports = { app, resolveFeedPath };
