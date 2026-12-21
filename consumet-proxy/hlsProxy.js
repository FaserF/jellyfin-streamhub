const { URL } = require('url');

function registerSegment(entry, fullSeg, reqHost, provider, episodeId, cat = 'sub') {
    if (!entry.segments) entry.segments = new Map();
    if (!entry.segIds) entry.segIds = new Map();
    let id = entry.segIds.get(fullSeg);
    if (id === undefined) {
        id = (entry.nextSegId || 0);
        entry.nextSegId = id + 1;
        entry.segIds.set(fullSeg, id);
        entry.segments.set(id, fullSeg);
    }
    return `http://${reqHost}/anime/${provider}/stream/${episodeId}/seg_${id}.ts?category=${cat}`;
}

function rewritePlaylist(m3u8Text, baseUrl, episodeId, provider, reqHost, entry, cat = 'sub') {
    const lines = m3u8Text.split('\n');
    const isMedia = m3u8Text.includes('#EXTINF:');
    if (isMedia) {
        return lines.map(line => {
            const trimmed = line.trim();
            if (!trimmed) return line;
            if (trimmed.startsWith('#')) {
                return line.replace(/URI="([^"]+)"/g, (_, uri) => {
                    const fullUri = new URL(uri, baseUrl).toString();
                    return `URI="${registerSegment(entry, fullUri, reqHost, provider, episodeId, cat)}"`;
                });
            }
            const fullSeg = new URL(trimmed, baseUrl).toString();
            return registerSegment(entry, fullSeg, reqHost, provider, episodeId, cat);
        }).join('\n');
    } else {
        return lines.map(line => {
            const trimmed = line.trim();
            if (!trimmed) return line;
            if (trimmed.startsWith('#')) {
                return line.replace(/URI="([^"]+)"/g, (_, uri) => {
                    const fullUri = new URL(uri, baseUrl).toString();
                    return `URI="http://${reqHost}/anime/${provider}/stream/${episodeId}/variant.m3u8?category=${cat}&u=${encodeURIComponent(fullUri)}"`;
                });
            }
            const fullVariant = new URL(trimmed, baseUrl).toString();
            return `http://${reqHost}/anime/${provider}/stream/${episodeId}/variant.m3u8?category=${cat}&u=${encodeURIComponent(fullVariant)}`;
        }).join('\n');
    }
}

module.exports = {
    registerSegment,
    rewritePlaylist
};
