const test = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const tls = require('node:tls');
const {
    BoundedMap,
    isBlockedIp,
    assertSafeHttpsUrl,
    isSameOriginUrl,
    stripCrossOriginHeaders,
    signStreamPath,
    verifyStreamSignature,
    createRateLimiter,
    authMiddleware
} = require('../security');
const { HttpProxyHttpsAgent, MAX_CONNECT_HEADER_BYTES } = require('../vpnClient');
const { rewritePlaylist } = require('../hlsProxy');
const { resolveFeedPath } = require('../index');
const { CloudStreamRegistry } = require('../providers/cloudstreamRegistry');

function withEnv(overrides, fn) {
    const prev = {};
    for (const k of Object.keys(overrides)) {
        prev[k] = process.env[k];
        if (overrides[k] === undefined) delete process.env[k];
        else process.env[k] = overrides[k];
    }
    try {
        return fn();
    } finally {
        for (const k of Object.keys(overrides)) {
            if (prev[k] === undefined) delete process.env[k];
            else process.env[k] = prev[k];
        }
    }
}

test('isBlockedIp blocks NAT64, 6to4, Teredo, and invalid IP strings', () => {
    const blocked = [
        '64:ff9b::1.2.3.4',
        '64:ff9b::c000:0201',
        '64:ff9b:1::1',
        '2002:0102:0304::1',
        '2001:0000:4136:e378:8000:63bf:3fff:fdd2',
        '2001::1',
        'not-an-ip',
        '',
        '999.999.999.999',
        'localhost'
    ];
    for (const ip of blocked) {
        assert.equal(isBlockedIp(ip), true, `Expected blocked IP: ${ip}`);
    }
    assert.equal(isBlockedIp('8.8.8.8'), false);
    assert.equal(isBlockedIp('2606:4700:4700::1111'), false);
});

test('assertSafeHttpsUrl rejects single-label internal hostnames', () => {
    assert.throws(() => assertSafeHttpsUrl('https://redis/info'), /single-label/i);
    assert.throws(() => assertSafeHttpsUrl('https://metadata/latest'), /single-label/i);
    assert.equal(assertSafeHttpsUrl('https://cdn.example.com/a.m3u8').hostname, 'cdn.example.com');
});

test('verifyStreamSignature rejects tampering on u, mediaId, and expired exp', () => {
    withEnv({ CONSUMET_PROXY_API_KEY: 'test-key-wave-d', CONSUMET_STREAM_SECRET: undefined }, () => {
        const exp = Math.floor(Date.now() / 1000) + 120;
        const path = '/movies/flixhq/stream/42/variant.m3u8';
        const query = { mediaId: 'movie-1', u: 'https://cdn.example.com/720p.m3u8' };
        const sig = signStreamPath(path, exp, query);
        assert.ok(sig);

        // Valid request
        assert.equal(verifyStreamSignature({ path, query: { ...query, exp: String(exp), sig } }), true);
        // Tampered ?u=
        assert.equal(verifyStreamSignature({ path, query: { mediaId: 'movie-1', u: 'https://evil.example.com/pwn.m3u8', exp: String(exp), sig } }), false);
        // Tampered ?mediaId=
        assert.equal(verifyStreamSignature({ path, query: { mediaId: 'movie-2', u: query.u, exp: String(exp), sig } }), false);
        // Removed ?u=
        assert.equal(verifyStreamSignature({ path, query: { mediaId: 'movie-1', exp: String(exp), sig } }), false);
        // Added unexpected ?u= to path-only signature
        const pathOnlySig = signStreamPath(path, exp);
        assert.equal(verifyStreamSignature({ path, query: { u: 'https://evil.example.com/x.m3u8', exp: String(exp), sig: pathOnlySig } }), false);
        // Expired exp
        const pastExp = Math.floor(Date.now() / 1000) - 10;
        const pastSig = signStreamPath(path, pastExp, query);
        assert.equal(verifyStreamSignature({ path, query: { ...query, exp: String(pastExp), sig: pastSig } }), false);
    });
});

test('hlsProxy rewritePlaylist signs variant and segment URLs when secret is set', () => {
    withEnv({ CONSUMET_PROXY_API_KEY: 'test-key-hls', CONSUMET_STREAM_SECRET: undefined }, () => {
        const entry = {};
        const master = '#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\n720p/index.m3u8\n';
        const out = rewritePlaylist(master, 'https://cdn.example.com/vod/master.m3u8', 'ep1', 'hianime', 'https://proxy.example.com', entry, 'sub');
        const parsed = new URL(out.split('\n').find((l) => l.startsWith('https://')));
        assert.equal(parsed.pathname, '/anime/hianime/stream/ep1/variant.m3u8');
        const query = Object.fromEntries(parsed.searchParams.entries());
        assert.ok(query.sig && query.exp);
        assert.equal(verifyStreamSignature({ path: parsed.pathname, query }), true);
    });
});

test('watch endpoint signs dubUrl with category=dub even when requested with category=sub', async () => {
    const http = require('node:http');
    const animeResolver = require('../animeResolver');
    const origResolve = animeResolver.resolveEpisodeStream;
    const origEnv = process.env.CONSUMET_PROXY_API_KEY;
    const origSecret = process.env.CONSUMET_STREAM_SECRET;
    process.env.CONSUMET_PROXY_API_KEY = 'test-key-dub-sig';
    delete process.env.CONSUMET_STREAM_SECRET;

    const indexPath = require.resolve('../index');
    const origCache = require.cache[indexPath];
    try {
        animeResolver.resolveEpisodeStream = async () => ({
            upstreamM3u8: 'https://cdn.example.com/vod/master.m3u8',
            referer: 'https://cdn.example.com/',
            hasDub: true,
            durationSeconds: 1420,
            subtitles: [{ url: 'https://cdn.example.com/en.vtt', lang: 'English' }]
        });
        delete require.cache[indexPath];
        const { app: testApp } = require('../index');
        const server = http.createServer(testApp);
        await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
        try {
            const { port } = server.address();
            const res = await fetch(`http://127.0.0.1:${port}/anime/hianime/watch/8129?category=sub`, {
                headers: { 'x-proxy-api-key': 'test-key-dub-sig' }
            });
            assert.equal(res.status, 200);
            const body = await res.json();
            assert.ok(body.dubUrl, 'expected dubUrl');
            const subParsed = new URL(body.sources[0].url);
            const dubParsed = new URL(body.dubUrl);
            assert.equal(verifyStreamSignature({ path: subParsed.pathname, query: Object.fromEntries(subParsed.searchParams.entries()) }), true);
            assert.equal(dubParsed.searchParams.get('category'), 'dub');
            assert.equal(verifyStreamSignature({ path: dubParsed.pathname, query: Object.fromEntries(dubParsed.searchParams.entries()) }), true);
        } finally {
            await new Promise((resolve) => server.close(resolve));
        }
    } finally {
        animeResolver.resolveEpisodeStream = origResolve;
        if (origCache) require.cache[indexPath] = origCache;
        else delete require.cache[indexPath];
        if (origEnv === undefined) delete process.env.CONSUMET_PROXY_API_KEY;
        else process.env.CONSUMET_PROXY_API_KEY = origEnv;
        if (origSecret === undefined) delete process.env.CONSUMET_STREAM_SECRET;
        else process.env.CONSUMET_STREAM_SECRET = origSecret;
    }
});

test('resolveFeedPath uses Object.hasOwn and rejects prototype keys', () => {
    assert.equal(resolveFeedPath('trending'), 'home');
    assert.equal(resolveFeedPath('most-popular'), 'most-popular');
    assert.equal(resolveFeedPath('__proto__'), 'top-airing');
    assert.equal(resolveFeedPath('constructor'), 'top-airing');
    assert.equal(resolveFeedPath('toString'), 'top-airing');
    assert.equal(resolveFeedPath('unknown'), 'top-airing');
});

test('isSameOriginUrl enforces exact HTTPS origin matching', () => {
    assert.equal(isSameOriginUrl('https://cdn.example.com/720p/index.m3u8', 'https://cdn.example.com/master.m3u8'), true);
    assert.equal(isSameOriginUrl('https://evil.example.com/720p/index.m3u8', 'https://cdn.example.com/master.m3u8'), false);
    assert.equal(isSameOriginUrl('https://cdn.example.com:8443/720p.m3u8', 'https://cdn.example.com/master.m3u8'), false);
    assert.equal(isSameOriginUrl('http://cdn.example.com/720p.m3u8', 'https://cdn.example.com/master.m3u8'), false);
});

test('stripCrossOriginHeaders strips sensitive headers only on cross-origin redirects', () => {
    const headers = {
        Referer: 'https://a.example.com/',
        Origin: 'https://a.example.com',
        'X-Requested-With': 'XMLHttpRequest',
        Accept: '*/*'
    };
    assert.deepEqual(stripCrossOriginHeaders(headers, 'https://a.example.com/1', 'https://a.example.com/2'), headers);
    assert.deepEqual(stripCrossOriginHeaders(headers, 'https://a.example.com/1', 'https://b.example.com/2'), { Accept: '*/*' });
});

test('HttpProxyHttpsAgent blocks private/single-label targets and caps CONNECT headers at 64KB', async () => {
    let connectCalls = 0;
    const blockedAgent = new HttpProxyHttpsAgent('http://127.0.0.1:8888', {
        lookupFn: (_host, cb) => cb(null, '10.0.0.5', 4),
        connectFn: () => { connectCalls += 1; throw new Error('Should not connect'); }
    });

    await assert.rejects(() => new Promise((res, rej) => {
        blockedAgent.createConnection({ host: 'internal.example.com', port: 443 }, (err, s) => (err ? rej(err) : res(s)));
    }), /Blocked/i);
    await assert.rejects(() => new Promise((res, rej) => {
        blockedAgent.createConnection({ host: '127.0.0.1', port: 443 }, (err, s) => (err ? rej(err) : res(s)));
    }), /Blocked/i);
    await assert.rejects(() => new Promise((res, rej) => {
        blockedAgent.createConnection({ host: 'redis', port: 443 }, (err, s) => (err ? rej(err) : res(s)));
    }), /single-label/i);
    assert.equal(connectCalls, 0);

    // Header cap test (> 64KB)
    const oversizedAgent = new HttpProxyHttpsAgent('http://127.0.0.1:8888', {
        lookupFn: (_host, cb) => cb(null, '93.184.216.34', 4),
        connectFn: () => {
            const sock = new EventEmitter();
            sock.destroyed = false;
            sock.setTimeout = () => sock;
            sock.write = () => {
                process.nextTick(() => {
                    sock.emit('data', Buffer.from(`HTTP/1.1 200 OK\r\nX-Pad: ${'A'.repeat(MAX_CONNECT_HEADER_BYTES + 128)}`));
                });
            };
            sock.destroy = () => { sock.destroyed = true; };
            process.nextTick(() => sock.emit('connect'));
            return sock;
        }
    });
    await assert.rejects(() => new Promise((res, rej) => {
        oversizedAgent.createConnection({ host: 'example.com', port: 443 }, (err, s) => (err ? rej(err) : res(s)));
    }), /64KB/i);
});

test('HttpProxyHttpsAgent resets timeout and unshifts trailing bytes after CONNECT 200', async () => {
    const events = [];
    const origTlsConnect = tls.connect;
    tls.connect = (opts) => {
        events.push({ tlsCalled: true, servername: opts.servername });
        return new EventEmitter();
    };
    try {
        const trailing = Buffer.from('TLS_HELLO_BYTES');
        const agent = new HttpProxyHttpsAgent('http://127.0.0.1:8888', {
            lookupFn: (_host, cb) => cb(null, '93.184.216.34', 4),
            connectFn: () => {
                const sock = new EventEmitter();
                sock.setTimeout = (ms) => { events.push({ timeout: ms }); return sock; };
                sock.unshift = (buf) => { events.push({ unshift: buf.toString('utf8') }); };
                sock.write = () => {
                    process.nextTick(() => {
                        sock.emit('data', Buffer.concat([Buffer.from('HTTP/1.1 200 Connection Established\r\n\r\n'), trailing]));
                    });
                };
                sock.destroy = () => {};
                process.nextTick(() => sock.emit('connect'));
                return sock;
            }
        });
        await new Promise((res, rej) => {
            agent.createConnection({ host: 'example.com', port: 443 }, (err, s) => (err ? rej(err) : res(s)));
        });
        assert.deepEqual(events, [
            { timeout: 15000 },
            { timeout: 0 },
            { unshift: 'TLS_HELLO_BYTES' },
            { tlsCalled: true, servername: 'example.com' }
        ]);
    } finally {
        tls.connect = origTlsConnect;
    }
});

test('authMiddleware allows OPTIONS preflight when CORS is configured and rate limiter caps requests', () => {
    withEnv({ CONSUMET_PROXY_API_KEY: 'secret', CORS_ALLOWED_ORIGINS: 'https://app.example.com' }, () => {
        let called = false;
        const req = { method: 'OPTIONS', path: '/anime/hianime/search/one', query: {}, headers: {}, get: () => '' };
        const res = { statusCode: 200, getHeader: () => '', status(c) { this.statusCode = c; return this; }, json() { return this; } };
        authMiddleware(req, res, () => { called = true; });
        assert.equal(called, true);
    });

    const limiter = createRateLimiter({ maxRequests: 2, windowMs: 60000 });
    const statuses = [];
    const req = { ip: '198.51.100.1', socket: {} };
    const makeRes = () => ({
        headers: {},
        statusCode: 200,
        setHeader(k, v) { this.headers[k] = v; },
        status(c) { this.statusCode = c; return this; },
        json() { statuses.push(this.statusCode); return this; }
    });
    limiter(req, makeRes(), () => statuses.push(200));
    limiter(req, makeRes(), () => statuses.push(200));
    const res3 = makeRes();
    limiter(req, res3, () => statuses.push(200));
    assert.deepEqual(statuses, [200, 200, 429]);
    assert.ok(res3.headers['Retry-After']);
});

test('CloudStreamRegistry uses BoundedMap for feedCache', () => {
    const cs = new CloudStreamRegistry();
    assert.equal(cs.feedCache instanceof BoundedMap, true);
    assert.equal(cs.feedCache.maxSize, 200);
});
