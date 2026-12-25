const test = require('node:test');
const assert = require('node:assert/strict');
const { normalizeSkipRange, extractSkipSegments } = require('../animeResolver');

test('normalizeSkipRange accepts valid ranges and rejects invalid ones', () => {
    assert.deepEqual(normalizeSkipRange({ start: 26, end: 115 }), { start: 26, end: 115 });
    assert.deepEqual(normalizeSkipRange({ start: '0', end: '90.5' }), { start: 0, end: 90.5 });

    assert.equal(normalizeSkipRange(null), null);
    assert.equal(normalizeSkipRange(undefined), null);
    assert.equal(normalizeSkipRange({ start: -1, end: 10 }), null);
    assert.equal(normalizeSkipRange({ start: 50, end: 50 }), null);
    assert.equal(normalizeSkipRange({ start: 100, end: 90 }), null);
    assert.equal(normalizeSkipRange({ start: 10, end: 12 }), null); // < 3s
    assert.equal(normalizeSkipRange({ start: NaN, end: 100 }), null);
    assert.equal(normalizeSkipRange({ start: 10, end: Infinity }), null);
});

test('extractSkipSegments handles megaplay top-level intro/outro', () => {
    const res = extractSkipSegments({
        intro: { start: 26, end: 115 },
        outro: { start: 1327, end: 1416 }
    });
    assert.deepEqual(res, {
        intro: { start: 26, end: 115 },
        outro: { start: 1327, end: 1416 }
    });
});

test('extractSkipSegments handles window.__P nested skip.intro/skip.outro', () => {
    const res = extractSkipSegments({
        src: 'https://cdn.example.com/master.m3u8',
        skip: {
            intro: { start: 5, end: 95 },
            outro: { start: 1300, end: 1390 }
        }
    });
    assert.deepEqual(res, {
        intro: { start: 5, end: 95 },
        outro: { start: 1300, end: 1390 }
    });
});

test('extractSkipSegments falls back to skip.* when top-level entry is invalid or null', () => {
    const res = extractSkipSegments({
        intro: { start: 0, end: 0 },
        outro: null,
        skip: {
            intro: { start: 12, end: 102 },
            outro: { start: 1320, end: 1410 }
        }
    });
    assert.deepEqual(res, {
        intro: { start: 12, end: 102 },
        outro: { start: 1320, end: 1410 }
    });
});

test('extractSkipSegments returns nulls for empty or malformed payloads', () => {
    assert.deepEqual(extractSkipSegments(null), { intro: null, outro: null });
    assert.deepEqual(extractSkipSegments({}), { intro: null, outro: null });
    assert.deepEqual(extractSkipSegments({ skip: { intro: { start: 10, end: 11 } } }), { intro: null, outro: null });
});
