    // ------------------------------------------------------------- loader ---

    function startLoader(surprise) {
        var s = t();
        var steps = surprise ? [s.surprising] : s.loading.slice();
        els.content.innerHTML = '<div class="ais-loading"><div class="ais-spin"></div><div class="ais-loadtxt">' + esc(steps[0]) + '...</div></div>';
        var txt = els.content.querySelector('.ais-loadtxt');
        var i = 0;
        stopLoader();
        if (steps.length > 1) {
            loadTimer = setInterval(function () {
                i = (i + 1) % steps.length;
                txt.textContent = steps[i] + '...';
            }, 1400);
        }
    }

    function stopLoader() { if (loadTimer) { clearInterval(loadTimer); loadTimer = null; } }

    // ------------------------------------------------------------- search ---

    function runSearch(prompt, opts) {
        opts = opts || {};
        showBack(true);
        startLoader(opts.server === 'surprise');
        recommend({ prompt: prompt, server: opts.server || 'normal', includeWatched: opts.includeWatched, excludeItemIds: opts.excludeItemIds })
            .then(function (data) {
                stopLoader();
                lastRun = { prompt: prompt, server: opts.server || 'normal', collection: !!opts.collection, includeWatched: opts.includeWatched, results: (data && data.results) || [] };
                renderResults(data, !!opts.collection);
                loadHistory().then(cacheHistory);
            })
            .catch(function (err) {
                stopLoader();
                var s = t();
                var msg = s.unavailable;
                if (err && err.status === 503) { msg = s.disabled; }
                else if (err && err.status === 504) { msg = s.timeout; }
                els.content.innerHTML = '<div class="ais-err">' + esc(msg) + '</div>';
            });
    }

    function cardHtml(r, i) {
        var img = imageUrl(r.itemId);
        return '<div class="ais-card" data-id="' + esc(r.itemId) + '" style="animation-delay:' + (i * 35) + 'ms">' +
            (img ? '<img class="ais-poster" loading="lazy" src="' + esc(img) + '" onerror="this.style.visibility=\'hidden\'" />' : '<div class="ais-poster"></div>') +
            '<div class="ais-cardname">' + esc(r.title) + '</div>' +
            (r.year ? '<div class="ais-cardyear">' + esc(r.year) + '</div>' : '') +
            (r.reason ? '<div class="ais-cardreason">' + esc(r.reason) + '</div>' : '') +
            '</div>';
    }

    function wireCards(root) {
        root.querySelectorAll('.ais-card').forEach(function (card) {
            card.addEventListener('click', function () { closePanel(); navigate(card.getAttribute('data-id')); });
        });
    }

    function defaultCollName() {
        var n = (lastRun && lastRun.prompt ? lastRun.prompt : 'AI collection').replace(/\s+/g, ' ').trim();
        return n ? n.charAt(0).toUpperCase() + n.slice(1) : 'AI collection';
    }

    function saveBarHtml() {
        var s = t();
        return '<div class="ais-savebar"><input class="ais-savein" type="text" value="' + esc(defaultCollName()) + '" placeholder="' + esc(s.savePlaceholder) + '" />' +
            '<button class="ais-savebtn" data-a="save">' + IC.layers + esc(s.save) + '</button></div>';
    }

    function wireSaveBar(results) {
        var saveBtn = els.content.querySelector('.ais-savebar [data-a="save"]');
        if (!saveBtn) { return; }
        saveBtn.addEventListener('click', function () {
            var s = t();
            var name = (els.content.querySelector('.ais-savein').value || '').trim() || 'AI collection';
            var ids = results.map(function (r) { return r.itemId; });
            saveBtn.disabled = true; saveBtn.innerHTML = IC.layers + esc(s.saving);
            createPlaylist(name, ids)
                .then(function () { toast(s.saved(name)); saveBtn.innerHTML = IC.layers + esc(s.saved(name)); })
                .catch(function () { saveBtn.disabled = false; saveBtn.innerHTML = IC.layers + esc(s.save); toast(s.saveFailed); });
        });
    }

    // Reveals the name-it-and-save bar at the top of the results on demand
    // (the "Save to playlist" footer button), or focuses it if already shown.
    function revealSaveBar(results) {
        var existing = els.content.querySelector('.ais-savebar');
        if (!existing) {
            existing = frag(saveBarHtml()).firstChild;
            els.content.insertBefore(existing, els.content.firstChild);
            wireSaveBar(results);
        }
        var inp = existing.querySelector('.ais-savein');
        if (inp) { inp.focus({ preventScroll: true }); inp.select(); }
        if (els.body) { els.body.scrollTop = 0; }
    }

    function renderResults(data, collection) {
        var s = t();
        var results = (data && data.results) || [];
        if (!results.length) { els.content.innerHTML = '<div class="ais-err">' + esc(s.noMatches) + '</div>'; return; }
        var html = '';
        if (collection) { html += saveBarHtml(); }
        if (data && data.answer) { html += '<div class="ais-answer">' + esc(data.answer) + '</div>'; }
        html += '<div class="ais-grid">' + results.map(cardHtml).join('') + '</div>';
        html += '<div class="ais-footer">' +
            '<button class="ais-ghost" data-a="more">' + IC.sparkle + esc(s.more) + '</button>' +
            (collection ? '' : '<button class="ais-ghost" data-a="savetoggle">' + IC.layers + esc(s.saveResults) + '</button>') +
            '</div>';
        els.content.innerHTML = html;
        wireCards(els.content);
        if (collection) { wireSaveBar(results); }

        var saveToggle = els.content.querySelector('[data-a="savetoggle"]');
        if (saveToggle) { saveToggle.addEventListener('click', function () { revealSaveBar(results); }); }

        var moreBtn = els.content.querySelector('[data-a="more"]');
        if (moreBtn) {
            moreBtn.addEventListener('click', function () {
                var shown = Array.prototype.map.call(els.content.querySelectorAll('.ais-card'), function (c) { return c.getAttribute('data-id'); });
                moreBtn.disabled = true; moreBtn.textContent = '...';
                recommend({ prompt: lastRun.prompt, server: lastRun.server, includeWatched: lastRun.includeWatched, excludeItemIds: shown })
                    .then(function (d) {
                        var more = (d && d.results) || [];
                        if (!more.length) { if (moreBtn.parentNode) { moreBtn.parentNode.removeChild(moreBtn); } return; }
                        var grid = els.content.querySelector('.ais-grid');
                        var start = grid.children.length;
                        var block = frag(more.map(function (r, k) { return cardHtml(r, start + k); }).join(''));
                        while (block.firstChild) { grid.appendChild(block.firstChild); }
                        wireCards(grid);
                        results.push.apply(results, more);
                        loadHistory().then(cacheHistory);
                        moreBtn.disabled = false; moreBtn.innerHTML = IC.sparkle + esc(t().more);
                    })
                    .catch(function () { moreBtn.disabled = false; moreBtn.innerHTML = IC.sparkle + esc(t().more); });
            });
        }
    }

    // ------------------------------------------------------------ history ---

    function renderHistory() {
        var s = t();
        loadHistory().then(function (list) {
            cacheHistory(list);
            if (!list.length) {
                var ex = s.examples.map(function (q) {
                    return '<div class="ais-row" data-ex="' + esc(q) + '"><span class="ais-exmark">' + IC.wand + '</span><div class="ais-rowtxt"><div class="ais-rowq">' + esc(q) + '</div></div><span class="ais-chev">' + IC.chev + '</span></div>';
                }).join('');
                els.content.innerHTML = '<div class="ais-empty"><h4>' + esc(s.emptyTitle) + '</h4><p>' + esc(s.emptyBody) + '</p></div><div class="ais-list">' + ex + '</div>';
                els.content.querySelectorAll('[data-ex]').forEach(function (row) {
                    row.addEventListener('click', function () { runSearch(row.getAttribute('data-ex'), {}); });
                });
                return;
            }
            var rows = list.map(function (h) {
                var thumbs = (h.items || []).slice(0, 3).map(function (it) {
                    var img = imageUrl(it.itemId);
                    return img ? '<img loading="lazy" src="' + esc(img) + '" onerror="this.style.visibility=\'hidden\'" />' : '<span class="ph"></span>';
                }).join('');
                var label = h.prompt && h.prompt.trim() ? capFirst(h.prompt) : (h.mode === 'surprise' ? s.surprise : s.title);
                var icon = h.mode === 'surprise' ? IC.dice : IC.clock;
                return '<div class="ais-rowwrap" data-id="' + esc(h.id) + '">' +
                    '<button class="ais-rowdel" data-a="del" title="' + esc(s.deleteEntry) + '" aria-label="' + esc(s.deleteEntry) + '">' + IC.close + '</button>' +
                    '<div class="ais-row">' +
                    '<div class="ais-thumbs">' + thumbs + '</div>' +
                    '<div class="ais-rowtxt"><div class="ais-rowq">' + esc(label) + '</div>' +
                    '<div class="ais-rowmeta">' + icon + '<span>' + esc(s.movies(h.count || (h.items || []).length)) + ' · ' + esc(relTime(h.at)) + '</span></div></div>' +
                    '<span class="ais-chev">' + IC.chev + '</span>' +
                    '</div>' +
                    '</div>';
            }).join('');
            els.content.innerHTML = '<div><div class="ais-sectlbl">' + esc(s.recent) + '</div><div class="ais-list">' + rows + '</div>' +
                '<div class="ais-footer" style="justify-content:flex-end;padding-top:6px"><button class="ais-clear" data-a="clear">' + esc(s.clear) + '</button></div></div>';
            els.content.querySelectorAll('.ais-rowwrap').forEach(function (wrap) {
                wireHistoryRow(wrap);
            });
            var clr = els.content.querySelector('[data-a="clear"]');
            if (clr) { clr.addEventListener('click', function () { deleteHistory(null).then(renderHistory); }); }
        });
    }

    // Removes one history entry from the DOM (collapse animation) and server,
    // falling back to a full re-render if the list becomes empty.
    function removeHistoryRow(wrap) {
        var id = wrap.getAttribute('data-id');
        historyCache = historyCache.filter(function (x) { return x.id !== id; });
        deleteHistory(id);
        wrap.style.transition = 'max-height .2s ease, opacity .2s ease';
        wrap.style.maxHeight = wrap.offsetHeight + 'px';
        requestAnimationFrame(function () {
            wrap.style.maxHeight = '0px';
            wrap.style.opacity = '0';
        });
        setTimeout(function () {
            if (wrap.parentNode) { wrap.parentNode.removeChild(wrap); }
            if (!els.content.querySelector('.ais-rowwrap')) { renderHistory(); }
        }, 210);
    }

    // Wires per-row deletion: a hover-revealed button on desktop (see the
    // `hover:hover` media query in CSS), and swipe-to-delete on touch, where
    // partial swipe reveals the same button and a fast/full swipe deletes
    // immediately.
    function wireHistoryRow(wrap) {
        var row = wrap.querySelector('.ais-row');
        var delBtn = wrap.querySelector('[data-a="del"]');
        var OPEN = 28, THRESH = 70;
        var startX = null, startY = null, dx = 0, axis = null, open = false;

        delBtn.addEventListener('click', function (e) { e.stopPropagation(); removeHistoryRow(wrap); });

        function setX(x, animate) {
            row.style.transition = animate ? 'transform .2s ease' : 'none';
            row.style.transform = 'translateX(' + x + 'px)';
        }

        row.addEventListener('touchstart', function (e) {
            var p = e.touches[0];
            startX = p.clientX; startY = p.clientY; dx = 0; axis = null;
        }, { passive: true });

        row.addEventListener('touchmove', function (e) {
            if (startX === null) { return; }
            var p = e.touches[0];
            var ddx = p.clientX - startX, ddy = p.clientY - startY;
            if (axis === null) { axis = Math.abs(ddx) > Math.abs(ddy) ? 'x' : 'y'; }
            if (axis !== 'x') { return; }
            e.preventDefault();
            dx = Math.max(0, Math.min(96, ddx + (open ? OPEN : 0)));
            setX(dx, false);
        }, { passive: false });

        row.addEventListener('touchend', function () {
            startX = null;
            if (axis !== 'x') { return; }
            if (dx > THRESH) { setX(row.offsetWidth, true); row.style.opacity = '0'; removeHistoryRow(wrap); return; }
            open = dx > 26;
            setX(open ? OPEN : 0, true);
        });

        row.addEventListener('click', function (e) {
            if (open) { e.stopPropagation(); open = false; setX(0, true); return; }
            openHistory(wrap.getAttribute('data-id'));
        });
    }

    function openHistory(id) {
        var s = t();
        var h = historyCache.filter(function (x) { return x.id === id; })[0];
        if (!h) { return; }
        showBack(true);
        lastRun = { prompt: h.prompt, server: h.mode === 'surprise' ? 'surprise' : 'normal', collection: false, results: h.items || [] };
        var items = h.items || [];
        var head = (h.answer && h.answer.trim()) ? h.answer : h.prompt;
        var html = (head ? '<div class="ais-answer">' + esc(head) + '</div>' : '') +
            '<div class="ais-grid">' + items.map(cardHtml).join('') + '</div>' +
            '<div class="ais-footer"><button class="ais-ghost" data-a="again">' + IC.sparkle + esc(s.searchAgain) + '</button>' +
            '<button class="ais-ghost" data-a="savetoggle">' + IC.layers + esc(s.saveResults) + '</button></div>';
        els.content.innerHTML = html;
        wireCards(els.content);
        els.content.querySelector('[data-a="again"]').addEventListener('click', function () {
            runSearch(h.prompt, { server: h.mode === 'surprise' ? 'surprise' : 'normal' });
        });
        els.content.querySelector('[data-a="savetoggle"]').addEventListener('click', function () { revealSaveBar(items); });
    }

    // -------------------------------------------------------------- toast ---

    function toast(msg) {
        if (!els.panel) { return; }
        var old = els.panel.querySelector('.ais-toast');
        if (old) { old.parentNode.removeChild(old); }
        var el = frag('<div class="ais-toast">' + IC.sparkle + '<span>' + esc(msg) + '</span></div>').firstChild;
        els.panel.appendChild(el);
        setTimeout(function () { if (el.parentNode) { el.parentNode.removeChild(el); } }, 3200);
    }

    // ------------------------------------------------------------ launcher ---

    var fab = null;
    var usable = false;

    function isPlaying() {
        var hash = (window.location.hash || '').toLowerCase();
        if (hash.indexOf('/video') !== -1) { return true; }
        var players = document.querySelectorAll('.videoPlayerContainer:not(.hide)');
        for (var i = 0; i < players.length; i++) {
            if (players[i] && players[i].offsetParent !== null) { return true; }
        }
        return false;
    }

    function ensureFab() {
        if (fab && fab.parentNode) { return; }
        fab = document.createElement('button');
        fab.className = 'ais-fab';
        fab.title = t().fabTitle;
        fab.setAttribute('aria-label', t().fabTitle);
        fab.innerHTML = IC.sparkle;
        fab.addEventListener('click', openPanel);
        document.body.appendChild(fab);
    }

    function removeFab() {
        if (fab && fab.parentNode) { fab.parentNode.removeChild(fab); }
        fab = null;
    }

    var popupEnabled = true;

    function updateLauncher() {
        if (usable && popupEnabled && !isPlaying()) { ensureFab(); }
        else { removeFab(); if (!usable || !popupEnabled) { closePanel(); } }
    }

    function refreshHealth() {
        var a = api();
        var endpoint = (a && typeof a.getUrl === 'function') ? a.getUrl('AiSearch/Health') : 'AiSearch/Health';

        function applyHealth(h) {
            usable = !!(h && h.enabled && h.configured);
            popupEnabled = !h || h.popup !== false;
            forcedLanguage = h && (h.language === 'fr' || h.language === 'en') ? h.language : null;
            aiRow.enabled = !!(h && h.aiRow);
            aiRow.explain = !!(h && h.explain);
            updateLauncher();
            aiRow.refresh();
        }

        if (typeof window.fetch === 'function') {
            window.fetch(endpoint)
                .then(function (r) { return r.ok ? r.json() : null; })
                .then(function (h) {
                    if (h) { applyHealth(h); }
                    else if (a && typeof a.ajax === 'function') {
                        a.ajax({ type: 'GET', url: a.getUrl('AiSearch/Health'), dataType: 'json' })
                            .then(applyHealth)
                            .catch(function () { });
                    }
                })
                .catch(function () {
                    if (a && typeof a.ajax === 'function') {
                        a.ajax({ type: 'GET', url: a.getUrl('AiSearch/Health'), dataType: 'json' })
                            .then(applyHealth)
                            .catch(function () { });
                    }
                });
            return;
        }

        if (!a || typeof a.ajax !== 'function' || typeof a.getUrl !== 'function') { return; }
        a.ajax({ type: 'GET', url: a.getUrl('AiSearch/Health'), dataType: 'json' })
            .then(applyHealth)
            .catch(function () { /* keep last known state */ });
    }

    // ------------------------------------------------------------- warm-up ---

    // Embedding servers unload idle models; reloading one takes seconds. Ask
    // the server to load it as soon as the user opens a search, so the model
    // is ready by the time they have typed something. The server ignores the
    // call when the backend was used recently.
    var lastWarm = 0;
    function warmUp() {
        var a = api();
        if (!a || typeof a.ajax !== 'function' || Date.now() - lastWarm < 60000) { return; }
        lastWarm = Date.now();
        a.ajax({ type: 'POST', url: a.getUrl('AiSearch/Warmup'), dataType: 'json' }).catch(function () { });
    }

    function isSearchPage() {
        return /^#!?\/search(\?|$)/i.test(window.location.hash || '');
    }

