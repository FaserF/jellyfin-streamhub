const { URL } = require('url');
const { BoundedMap, normalizeBaseUrl, signStreamPath } = require('./security');

const MAX_SEGMENTS_PER_ENTRY = 5000;

function formatSignedStreamUrl(proxyBase, pathPart, baseQuery, signParams, exp) {
    const sig = signStreamPath(pathPart, exp, signParams);
    return `${proxyBase}${pathPart}?${baseQuery}${sig ? `&exp=${exp}&sig=${sig}` : ''}`;
}

function registerSegment(entry, fullSeg, reqHostOrBaseUrl, provider, episodeId, cat = 'sub', exp = Math.floor(Date.now() / 1000) + 6 * 3600) {
    if (!entry.segments) entry.segments = new BoundedMap(MAX_SEGMENTS_PER_ENTRY);
    if (!entry.segIds) entry.segIds = new BoundedMap(MAX_SEGMENTS_PER_ENTRY);
    let id = entry.segIds.get(fullSeg);
    if (id === undefined) {
        id = (entry.nextSegId || 0);
        entry.nextSegId = id + 1;
        entry.segIds.set(fullSeg, id);
        entry.segments.set(id, fullSeg);
    }
    const proxyBase = normalizeBaseUrl(reqHostOrBaseUrl);
    const pathPart = `/anime/${encodeURIComponent(provider)}/stream/${encodeURIComponent(episodeId)}/seg_${id}.ts`;
    return formatSignedStreamUrl(proxyBase, pathPart, `category=${encodeURIComponent(cat)}`, { category: cat }, exp);
}

function rewritePlaylist(m3u8Text, baseUrl, episodeId, provider, reqHostOrBaseUrl, entry, cat = 'sub') {
    const proxyBase = normalizeBaseUrl(reqHostOrBaseUrl);
    const exp = Math.floor(Date.now() / 1000) + 6 * 3600;
    const lines = m3u8Text.split('\n');
    const isMedia = m3u8Text.includes('#EXTINF:');
    if (isMedia) {
        return lines.map(line => {
            const trimmed = line.trim();
            if (!trimmed) return line;
            if (trimmed.startsWith('#')) {
                return line.replace(/URI="([^"]+)"/g, (_, uri) => {
                    const fullUri = new URL(uri, baseUrl).toString();
                    return `URI="${registerSegment(entry, fullUri, proxyBase, provider, episodeId, cat, exp)}"`;
                });
            }
            const fullSeg = new URL(trimmed, baseUrl).toString();
            return registerSegment(entry, fullSeg, proxyBase, provider, episodeId, cat, exp);
        }).join('\n');
    } else {
        const variantPath = `/anime/${encodeURIComponent(provider)}/stream/${encodeURIComponent(episodeId)}/variant.m3u8`;
        const buildVariant = (fullUri) => formatSignedStreamUrl(
            proxyBase,
            variantPath,
            `category=${encodeURIComponent(cat)}&u=${encodeURIComponent(fullUri)}`,
            { category: cat, u: fullUri },
            exp
        );
        return lines.map(line => {
            const trimmed = line.trim();
            if (!trimmed) return line;
            if (trimmed.startsWith('#')) {
                return line.replace(/URI="([^"]+)"/g, (_, uri) => {
                    const fullUri = new URL(uri, baseUrl).toString();
                    return `URI="${buildVariant(fullUri)}"`;
                });
            }
            const fullVariant = new URL(trimmed, baseUrl).toString();
            return buildVariant(fullVariant);
        }).join('\n');
    }
}

module.exports = {
    registerSegment,
    rewritePlaylist
};
