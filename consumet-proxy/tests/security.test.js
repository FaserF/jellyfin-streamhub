const test = require('node:test');
const assert = require('node:assert/strict');
const {
    BoundedMap,
    isBlockedIp,
    isValidHostHeader,
    normalizeBaseUrl,
    getSafeBaseUrl,
    assertSafeHttpsUrl,
    signStreamPath,
    authMiddleware
} = require('../security');
const { rewritePlaylist } = require('../hlsProxy');
const animeResolver = require('../animeResolver');

function createMockReq({ path = '/anime/hianime/search/test', headers = {}, protocol = 'http', query = {} } = {}) {
    const lower = Object.fromEntries(Object.entries(headers).map(([k, v]) => [k.toLowerCase(), v]));
    return {
        path,
        protocol,
        query,
        headers: lower,
        get(name) {
            return lower[String(name).toLowerCase()];
        }
    };
}

function createMockRes() {
    return {
        statusCode: 200,
        body: null,
        status(code) {
            this.statusCode = code;
            return this;
        },
        json(payload) {
            this.body = payload;
            return this;
        }
    };
}

test('assertSafeHttpsUrl allows public HTTPS URLs', () => {
    assert.equal(assertSafeHttpsUrl('https://cdn.example.com/hls/master.m3u8').hostname, 'cdn.example.com');
    assert.equal(assertSafeHttpsUrl('https://100.128.0.1/stream.m3u8').hostname, '100.128.0.1');
    assert.equal(assertSafeHttpsUrl('https://172.32.0.1/stream.m3u8').hostname, '172.32.0.1');
});

test('assertSafeHttpsUrl blocks HTTP, magnet, torrent, loopback, RFC1918, link-local, CGNAT, unspecified, and IPv4-mapped IPv6', () => {
    const blocked = [
        'http://cdn.example.com/master.m3u8',
        'magnet:?xt=urn:btih:0123456789abcdef',
        'https://cdn.example.com/file.torrent',
        'https://127.0.0.1/secret',
        'https://127.1/secret',
        'https://0.0.0.0/secret',
        'https://localhost/secret',
        'https://api.localhost/secret',
        'https://svc.internal/secret',
        'https://box.local/secret',
        'https://10.0.0.1/secret',
        `https://${[172, 16, 0, 1].join('.')}/secret`,
        `https://${[172, 31, 255, 254].join('.')}/secret`,
        `https://${[192, 168, 1, 1].join('.')}/secret`,
        'https://169.254.169.254/latest/meta-data/',
        `https://${[100, 64, 0, 1].join('.')}/secret`,
        `https://${[100, 127, 255, 254].join('.')}/secret`,
        'https://[::]/secret',
        'https://[::1]/secret',
        'https://[::ffff:10.0.0.1]/secret',
        'https://[::ffff:127.0.0.1]/secret',
        'https://[fc00::1]/secret',
        'https://[fd12:3456::1]/secret',
        'https://[fe80::1]/secret'
    ];
    for (const url of blocked) {
        assert.throws(() => assertSafeHttpsUrl(url), `Expected blocked URL: ${url}`);
    }
});

test('assertSafeHttpsUrl allowLocalHttp permits only loopback HTTP', () => {
    assert.equal(assertSafeHttpsUrl('http://127.0.0.1:8080/health', true).hostname, '127.0.0.1');
    assert.equal(assertSafeHttpsUrl('http://localhost:3000/health', true).hostname, 'localhost');
    assert.equal(assertSafeHttpsUrl('http://[::1]:3000/health', true).hostname, '[::1]');
    assert.throws(() => assertSafeHttpsUrl('http://10.0.0.1:8080/health', true));
    assert.throws(() => assertSafeHttpsUrl('http://169.254.169.254/latest/meta-data/', true));
});

test('isBlockedIp blocks non-public IPv4 and IPv6 addresses including zone IDs', () => {
    assert.equal(isBlockedIp([10, 0, 0, 5].join('.')), true);
    assert.equal(isBlockedIp([169, 254, 169, 254].join('.')), true);
    assert.equal(isBlockedIp([100, 64, 0, 1].join('.')), true);
    assert.equal(isBlockedIp('::ffff:10.0.0.1'), true);
    assert.equal(isBlockedIp('::ffff:0a00:0001'), true);
    assert.equal(isBlockedIp('fe80::1%eth0'), true);
    assert.equal(isBlockedIp('1.1.1.1'), false);
    assert.equal(isBlockedIp('2606:4700:4700::1111'), false);
});

test('authMiddleware fails closed with 503 when CONSUMET_PROXY_API_KEY is unset', () => {
    const prevKey = process.env.CONSUMET_PROXY_API_KEY;
    const prevAllow = process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED;
    const prevSecret = process.env.CONSUMET_STREAM_SECRET;
    try {
        delete process.env.CONSUMET_PROXY_API_KEY;
        delete process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED;
        delete process.env.CONSUMET_STREAM_SECRET;

        let nextCalled = false;
        const res = createMockRes();
        authMiddleware(createMockReq(), res, () => { nextCalled = true; });
        assert.equal(nextCalled, false);
        assert.equal(res.statusCode, 503);

        // /health remains accessible
        nextCalled = false;
        authMiddleware(createMockReq({ path: '/health' }), createMockRes(), () => { nextCalled = true; });
        assert.equal(nextCalled, true);

        // Explicit opt-in allows unauthenticated access
        process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED = 'true';
        nextCalled = false;
        authMiddleware(createMockReq(), createMockRes(), () => { nextCalled = true; });
        assert.equal(nextCalled, true);
    } finally {
        if (prevKey === undefined) delete process.env.CONSUMET_PROXY_API_KEY;
        else process.env.CONSUMET_PROXY_API_KEY = prevKey;
        if (prevAllow === undefined) delete process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED;
        else process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED = prevAllow;
        if (prevSecret === undefined) delete process.env.CONSUMET_STREAM_SECRET;
        else process.env.CONSUMET_STREAM_SECRET = prevSecret;
    }
});

test('authMiddleware enforces API key and valid HMAC signatures when configured', () => {
    const prevKey = process.env.CONSUMET_PROXY_API_KEY;
    const prevAllow = process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED;
    try {
        process.env.CONSUMET_PROXY_API_KEY = 'super-secret-test-key';
        delete process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED;

        let nextCalled = false;
        const res401 = createMockRes();
        authMiddleware(createMockReq(), res401, () => { nextCalled = true; });
        assert.equal(nextCalled, false);
        assert.equal(res401.statusCode, 401);

        nextCalled = false;
        authMiddleware(createMockReq({ headers: { 'x-proxy-api-key': 'super-secret-test-key' } }), createMockRes(), () => {
            nextCalled = true;
        });
        assert.equal(nextCalled, true);

        nextCalled = false;
        authMiddleware(createMockReq({ headers: { authorization: 'Bearer super-secret-test-key' } }), createMockRes(), () => {
            nextCalled = true;
        });
        assert.equal(nextCalled, true);

        const exp = Math.floor(Date.now() / 1000) + 60;
        const path = '/movies/flixhq/stream/123/master.m3u8';
        const sig = signStreamPath(path, exp);
        nextCalled = false;
        authMiddleware(createMockReq({ path, query: { sig, exp: String(exp) } }), createMockRes(), () => {
            nextCalled = true;
        });
        assert.equal(nextCalled, true);
    } finally {
        if (prevKey === undefined) delete process.env.CONSUMET_PROXY_API_KEY;
        else process.env.CONSUMET_PROXY_API_KEY = prevKey;
        if (prevAllow === undefined) delete process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED;
        else process.env.CONSUMET_PROXY_ALLOW_UNAUTHENTICATED = prevAllow;
    }
});

test('getSafeBaseUrl and hlsProxy sanitize scheme and host headers', () => {
    const prevPublic = process.env.PUBLIC_BASE_URL;
    try {
        delete process.env.PUBLIC_BASE_URL;
        assert.equal(isValidHostHeader('stream.example.com:8443'), true);
        assert.equal(isValidHostHeader('[::1]:3000'), true);
        assert.equal(isValidHostHeader('evil.com/path@victim'), false);
        assert.equal(isValidHostHeader('evil.com\r\nX-Test: 1'), false);

        const httpsReq = createMockReq({
            headers: { host: 'stream.example.com:8443', 'x-forwarded-proto': 'https, http' },
            protocol: 'http'
        });
        assert.equal(getSafeBaseUrl(httpsReq, 3000), 'https://stream.example.com:8443');

        const badProtoReq = createMockReq({
            headers: { host: 'evil.com/inject@example.com', 'x-forwarded-proto': 'javascript' },
            protocol: 'ftp'
        });
        assert.equal(getSafeBaseUrl(badProtoReq, 3000), 'http://127.0.0.1:3000');

        assert.equal(normalizeBaseUrl('https://proxy.example.com/extra'), 'https://proxy.example.com');
        assert.equal(normalizeBaseUrl('evil.com/path@victim', 4000), 'http://127.0.0.1:4000');

        const entry = {};
        const masterPlaylist = '#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\n720p/index.m3u8\n';
        const rewrittenMaster = rewritePlaylist(
            masterPlaylist,
            'https://cdn.example.com/vod/master.m3u8',
            'ep1',
            'hianime',
            'https://proxy.example.com',
            entry,
            'sub'
        );
        assert.match(rewrittenMaster, /^https:\/\/proxy\.example\.com\/anime\/hianime\/stream\/ep1\/variant\.m3u8\?/m);

        const mediaPlaylist = '#EXTM3U\n#EXTINF:4.0,\nseg0.ts\n#EXTINF:4.0,\nseg0.ts\n';
        const rewrittenMedia = rewritePlaylist(
            mediaPlaylist,
            'https://cdn.example.com/vod/720p/index.m3u8',
            'ep1',
            'hianime',
            'evil.com/inject@host',
            entry,
            'sub'
        );
        const fallbackPort = process.env.PORT || 3000;
        assert.match(
            rewrittenMedia,
            new RegExp(`^http://127\\.0\\.0\\.1:${fallbackPort}/anime/hianime/stream/ep1/seg_0\\.ts\\?category=sub$`, 'm')
        );
        assert.equal(entry.segments instanceof BoundedMap, true);
        assert.equal(entry.segments.size, 1);

        process.env.PUBLIC_BASE_URL = 'https://public.example.com/subpath';
        assert.equal(getSafeBaseUrl(badProtoReq, 3000), 'https://public.example.com');
    } finally {
        if (prevPublic === undefined) delete process.env.PUBLIC_BASE_URL;
        else process.env.PUBLIC_BASE_URL = prevPublic;
    }
});

test('BoundedMap evicts oldest and expired entries past maxSize', () => {
    const cache = new BoundedMap(3, (v) => Boolean(v && v.expired));
    cache.set('a', { val: 1, expired: false });
    cache.set('b', { val: 2, expired: true });
    cache.set('c', { val: 3, expired: false });
    // Refresh 'a' so 'c' becomes oldest live entry
    assert.equal(cache.get('a').val, 1);
    // Inserting 'd' should sweep expired 'b' instead of evicting live 'a' or 'c'
    cache.set('d', { val: 4, expired: false });
    assert.equal(cache.size, 3);
    assert.equal(cache.has('b'), false);
    assert.equal(cache.has('a'), true);
    assert.equal(cache.has('c'), true);
    assert.equal(cache.has('d'), true);

    // Inserting 'e' with no expired entries evicts oldest ('c')
    cache.set('e', { val: 5, expired: false });
    assert.equal(cache.size, 3);
    assert.equal(cache.has('c'), false);
    assert.equal(cache.has('a'), true);
    assert.equal(cache.has('d'), true);
    assert.equal(cache.has('e'), true);
});

test('animeResolver rejects unsafe URLs and uses bounded caches', async () => {
    assert.equal(animeResolver.episodeCache instanceof BoundedMap, true);
    assert.equal(animeResolver.animeInfoCache instanceof BoundedMap, true);
    assert.equal(animeResolver.trendingCache instanceof BoundedMap, true);
    await assert.rejects(() => animeResolver.fetchUrl('http://insecure.example.com/a'), /non-HTTPS/i);
    await assert.rejects(() => animeResolver.fetchUrl('https://169.254.169.254/latest/meta-data/'), /Blocked/i);
    await assert.rejects(() => animeResolver.fetchSegmentBuffer('http://insecure.example.com/seg.ts', 'https://hianime.fm/'), /non-HTTPS/i);
    await assert.rejects(() => animeResolver.fetchSegmentBuffer('https://127.0.0.1/seg.ts', 'https://hianime.fm/'), /Blocked/i);
});
