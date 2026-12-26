    // ----------------------------------------------------- AI Search row ---

    // Jellyfin answers a search only once every search provider has, so
    // meaning matches merged into its results would hold back the title
    // matches. Instead, the web client marks its search requests (the server
    // then leaves them alone) and this script shows the meaning matches in a
    // row of their own under Jellyfin's results, fetched separately, each with
    // a short reason.
    var aiRow = (function () {
        var state = { enabled: false, explain: false };
        var cache = {};        // term -> { status: 'pending'|'done', items, explained }
        var pending = false;
        var timer = null;
        var lastTerm = null;

        var activeMatchesReq = null;

        function isSearchUrl(url) {
            if (!url) { return false; }
            var s = String(url).toLowerCase();
            return s.indexOf('searchterm=') >= 0 || s.indexOf('/search/hints') >= 0 || (s.indexOf('/items') >= 0 && (s.indexOf('search') >= 0 || s.indexOf('term') >= 0));
        }

        function hookApiClient() {
            var client = window.ApiClient;
            if (!client) { return; }
            var targets = [client];
            var proto = Object.getPrototypeOf(client);
            if (proto && proto !== Object.prototype) { targets.push(proto); }

            targets.forEach(function (tgt) {
                if (!tgt || tgt.__aisHooked) { return; }
                tgt.__aisHooked = true;

                if (typeof tgt.ajax === 'function') {
                    var origAjax = tgt.ajax;
                    tgt.ajax = function (options) {
                        if (options && options.url && isSearchUrl(options.url)) {
                            options.headers = options.headers || {};
                            options.headers['X-AiSearch-Row'] = '1';
                        }
                        return origAjax.apply(this, arguments);
                    };
                }

                if (typeof tgt.fetchWithCredentials === 'function') {
                    var origFwc = tgt.fetchWithCredentials;
                    tgt.fetchWithCredentials = function (url, options) {
                        if (isSearchUrl(url)) {
                            options = options || {};
                            options.headers = options.headers || {};
                            if (typeof options.headers.set === 'function') {
                                options.headers.set('X-AiSearch-Row', '1');
                            } else {
                                options.headers['X-AiSearch-Row'] = '1';
                            }
                        }
                        return origFwc.apply(this, arguments);
                    };
                }
            });
        }

        function hashParam(name) {
            var hash = window.location.hash || '';
            var q = hash.indexOf('?') >= 0 ? hash.slice(hash.indexOf('?') + 1) : '';
            var m = new RegExp('(?:^|&)' + name + '=([^&]*)').exec(q);
            if (!m) { return null; }
            try { return decodeURIComponent(m[1].replace(/\+/g, ' ')); } catch (e) { return m[1]; }
        }

        function currentTerm() {
            var q = hashParam('query') || hashParam('searchTerm') || hashParam('q');
            if (!q) {
                var input = document.querySelector('#searchPage input[type="search"], #searchPage input.search-input, #searchPage input, input[type="search"], input.search-input, input.emby-input');
                if (input && typeof input.value === 'string') {
                    q = input.value;
                }
            }
            if (!q) { return ''; }
            var trimmed = q.trim();
            return trimmed.length >= 2 ? trimmed : '';
        }

        // Tell the server the web client shows meaning matches itself, so
        // Jellyfin's title results are not held back by them.
        function hookRequests() {
            hookApiClient();

            var proto = window.XMLHttpRequest && window.XMLHttpRequest.prototype;
            if (proto && !proto.__aisHooked) {
                proto.__aisHooked = true;
                var open = proto.open;
                var send = proto.send;
                proto.open = function (method, url) {
                    this.__aisUrl = typeof url === 'string' ? url : String(url || '');
                    return open.apply(this, arguments);
                };
                proto.send = function () {
                    if (isSearchUrl(this.__aisUrl)) {
                        try { this.setRequestHeader('X-AiSearch-Row', '1'); } catch (e) { /* ignore */ }
                    }
                    return send.apply(this, arguments);
                };
            }

            if (typeof window.fetch === 'function' && !window.fetch.__aisHooked) {
                var original = window.fetch;
                var wrapped = function (input, init) {
                    var url = typeof input === 'string' ? input : (input && input.url) || '';
                    if (isSearchUrl(url)) {
                        try {
                            if (typeof Request !== 'undefined' && input instanceof Request) {
                                var newHeaders = new Headers(input.headers);
                                newHeaders.set('X-AiSearch-Row', '1');
                                input = new Request(input, { headers: newHeaders });
                            } else {
                                init = Object.assign({}, init || {});
                                var headers = new Headers(init.headers || {});
                                headers.set('X-AiSearch-Row', '1');
                                init.headers = headers;
                            }
                        } catch (e) { /* fall through */ }
                    }
                    return original.call(this, input, init);
                };
                wrapped.__aisHooked = true;
                window.fetch = wrapped;
            }
        }

        function load(term) {
            var a = api();
            if (!a || cache[term]) { schedule(); return; }
            if (activeMatchesReq && typeof activeMatchesReq.abort === 'function') {
                try { activeMatchesReq.abort(); } catch (e) { /* ignore */ }
                activeMatchesReq = null;
            }
            if (/\b(yt|youtube)\b/i.test(term)) {
                cache[term] = { status: 'done', items: [] };
                schedule();
                return;
            }
            var entry = cache[term] = { status: 'pending', items: [] };
            var url = 'AiSearch/Matches?term=' + encodeURIComponent(term) + '&locale=' + locale();
            var parentId = hashParam('parentId');
            if (parentId) { url += '&parentId=' + encodeURIComponent(parentId); }
            schedule();
            activeMatchesReq = a.ajax({ type: 'GET', url: a.getUrl(url), dataType: 'json' })
                .then(function (r) {
                    activeMatchesReq = null;
                    entry.status = 'done';
                    entry.items = (r && r.items) || [];
                    schedule();
                })
                .catch(function () {
                    activeMatchesReq = null;
                    entry.status = 'done';
                    entry.items = [];
                    schedule();
                });
        }

        function explain(term) {
            var entry = cache[term];
            var a = api();
            if (!state.explain || !a || !entry || entry.explained || !entry.items.length) { return; }
            entry.explained = true;
            a.ajax({
                type: 'POST', url: a.getUrl('AiSearch/Explain'), dataType: 'json', contentType: 'application/json',
                data: JSON.stringify({ term: term, locale: locale(), itemIds: entry.items.map(function (it) { return it.id; }) })
            }).then(function (r) {
                var reasons = (r && r.reasons) || {};
                entry.items.forEach(function (it) { if (reasons[it.id]) { it.reason = reasons[it.id]; } });
                schedule();
            }).catch(function () { });
        }

        function typeLabel(type) {
            var s = t();
            return type === 'Episode' ? s.typeEpisode : type === 'Series' ? s.typeSeries : s.typeMovie;
        }

        function cardHtml(it) {
            var wide = it.type === 'Episode';
            var title = wide && it.seriesName ? it.seriesName : it.name;
            var meta = [];
            if (wide) {
                var se = (it.seasonNumber != null ? 'S' + it.seasonNumber : '') + (it.episodeNumber != null ? 'E' + it.episodeNumber : '');
                meta.push((se ? se + ' \u00b7 ' : '') + it.name);
            } else {
                if (it.year) { meta.push(it.year); }
                meta.push(typeLabel(it.type));
            }
            var why = it.reason || it.why || '';
            var img = '';
            var imgTargetId = it.primaryImageId || (it.hasImage ? it.id : null);
            if (imgTargetId) {
                try {
                    var candidateImg = api().getImageUrl(imgTargetId, { type: 'Primary', maxHeight: wide ? 240 : 360, quality: 90 });
                    if (typeof candidateImg === 'string' && /^(?:https?:\/\/|\/(?!\/))[^\s'"()\\<>]*$/i.test(candidateImg)) {
                        img = candidateImg;
                    }
                } catch (e) { /* no image */ }
            }
            return '<div class="ais-rcard' + (wide ? ' wide' : '') + '" data-id="' + esc(it.id) + '" tabindex="0" title="' + esc(title) + '">' +
                (img ? '<div class="ais-rimg" style="background-image:url(\'' + esc(img) + '\')"></div>' : '<div class="ais-rimg ais-noimg">' + IC.sparkle + '</div>') +
                '<div class="ais-rname">' + esc(title) + '</div>' +
                '<div class="ais-rmeta">' + esc(meta.join(' \u00b7 ')) + '</div>' +
                '<div class="ais-rwhy">' + IC.sparkle + '<span>' + esc(why) + '</span></div>' +
                '<div class="ais-rsnip">' + esc(it.snippet || '') + '</div>' +
                '</div>';
        }

        function skeletonHtml() {
            var card = '<div class="ais-rcard sk"><div class="ais-rimg"></div><div class="ais-rname"></div><div class="ais-rmeta"></div>' +
                '<div class="ais-rwhy"></div><div class="ais-rsnip"></div></div>';
            return new Array(7).join(card);
        }

        function removeRow() {
            var row = document.getElementById('ais-airow');
            if (row && row.parentNode) { row.parentNode.removeChild(row); }
            var noMsg = document.querySelector('.noItemsMessage');
            if (noMsg) { noMsg.style.display = ''; }
        }

        function createRow() {
            var row = document.createElement('div');
            row.id = 'ais-airow';
            row.className = 'ais-airow';
            row.addEventListener('click', function (e) {
                var card = e.target.closest && e.target.closest('.ais-rcard:not(.sk)');
                if (card) { navigate(card.getAttribute('data-id')); }
            });
            row.addEventListener('keydown', function (e) {
                var card = e.target.closest && e.target.closest('.ais-rcard:not(.sk)');
                if (card && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); navigate(card.getAttribute('data-id')); }
            });
            return row;
        }

        // Swaps the reasons in place once the model has written them, so the
        // cards (and the scroll position) stay exactly where they are.
        function patchReasons(row, entry) {
            entry.items.forEach(function (it) {
                if (!it.reason) { return; }
                var span = row.querySelector('.ais-rcard[data-id="' + it.id + '"] .ais-rwhy span');
                if (span && span.textContent !== it.reason) { span.textContent = it.reason; }
            });
        }

        function render() {
            pending = false;
            var page = document.getElementById('searchPage') || document.querySelector('.searchPage, .page, [data-role="page"], .mainAnimatedPage, main');
            var term = currentTerm();
            if (!state.enabled || !isSearchPage() || !page || !term || term.length < 2) { removeRow(); return; }

            var entry = cache[term];
            if (!entry) { removeRow(); return; }

            // A finished search with no meaning match: no row at all.
            if (entry.status === 'done' && !entry.items.length) { removeRow(); return; }

            // Anchor under Jellyfin's own outcome (its result rows or its "no
            // results" message).
            var results = page.querySelector('.searchResults') || page.querySelector('.noItemsMessage') || page.querySelector('.searchSuggestions') || page.firstElementChild || page;
            if (!results) { return; }

            var row = document.getElementById('ais-airow');
            if (!row) { row = createRow(); }

            var s = t();
            var ready = entry.status === 'done';
            var hasItems = ready && entry.items && entry.items.length > 0;
            var noMsg = page.querySelector('.noItemsMessage');
            var isNoTitleHits = !!noMsg;

            if (noMsg) {
                // If AI row has matches or is currently loading them, hide Jellyfin's conflicting "Sorry! No results found"
                if (hasItems || !ready) {
                    noMsg.style.display = 'none';
                } else {
                    noMsg.style.display = '';
                }
            }

            var bannerHtml = (isNoTitleHits && hasItems)
                ? '<div class="ais-nobanner">' + IC.sparkle + '<span>' + esc(s.noTitleMatchesBanner(term)) + '</span></div>'
                : '';

            var progressHtml = (!ready)
                ? '<div class="ais-progress-wrap"><div class="ais-progress-bar"><div class="ais-progress-fill"></div></div><div class="ais-progress-label">' + esc(s.rowLoading) + '</div></div>'
                : '';

            var structure = term + '|' + (ready ? entry.items.map(function (it) { return it.id; }).join(',') : 'loading') + '|' + isNoTitleHits;
            if (row.getAttribute('data-structure') !== structure) {
                var heading = '<h2 class="sectionTitle sectionTitle-cards padded-left padded-right ais-rowtitle">' + IC.sparkle +
                    '<span>' + esc(s.rowTitle) + '</span><span class="ais-rowsub">' + esc(s.rowSub(term)) + '</span></h2>';
                row.innerHTML = bannerHtml + heading + progressHtml + '<div class="ais-rscroll"' + (ready ? '' : ' aria-busy="true" aria-label="' + esc(s.rowLoading) + '"') + '>' +
                    (ready ? entry.items.map(cardHtml).join('') : skeletonHtml()) + '</div>';
                row.setAttribute('data-structure', structure);
            }
            if (ready) { patchReasons(row, entry); }

            // Only move the row when it is not already somewhere after the
            // results: other scripts may add their own blocks below them, and
            // fighting over the exact spot makes the page twitch.
            if (results && (row.parentNode !== results.parentNode
                || !(results.compareDocumentPosition(row) & Node.DOCUMENT_POSITION_FOLLOWING))) {
                if (results === page) {
                    page.appendChild(row);
                } else if (results.nextSibling) {
                    results.parentNode.insertBefore(row, results.nextSibling);
                } else {
                    results.parentNode.appendChild(row);
                }
            }

            if (ready && lastTerm === term && !entry.explainQueued) {
                entry.explainQueued = true;
                setTimeout(function () { if (currentTerm() === term) { explain(term); } else { entry.explainQueued = false; } }, 900);
            }
        }

        function schedule() {
            if (pending) { return; }
            pending = true;
            // Animation frames are paused in a background tab; a timer still
            // runs, so the row is ready when the user switches back.
            if (document.hidden || !window.requestAnimationFrame) { setTimeout(render, 50); }
            else { window.requestAnimationFrame(render); }
        }

        // Follow the search box (the web client keeps it in the URL), with a
        // short pause so typing does not fire a request per keystroke.
        function onTermChange() {
            if (!state.enabled || !isSearchPage()) {
                clearTimeout(timer);
                removeRow();
                return;
            }
            var term = currentTerm();
            if (!term || term.length < 2) {
                lastTerm = '';
                clearTimeout(timer);
                removeRow();
                return;
            }
            if (term === lastTerm) { schedule(); return; }
            lastTerm = term;
            clearTimeout(timer);
            schedule();
            timer = setTimeout(function () { if (currentTerm() === term) { load(term); } }, 400);
        }

        function start() {
            hookRequests();
            new MutationObserver(function () { if (state.enabled && isSearchPage()) { schedule(); } })
                .observe(document.body, { childList: true, subtree: true });
            window.addEventListener('hashchange', onTermChange);
            setInterval(onTermChange, 300);
        }

        state.start = start;
        state.refresh = onTermChange;
        return state;
    }());

    // Hook requests right away: the web client may search before it is ready.
    aiRow.start();

    function onRoute() {
        updateLauncher();
        if (isSearchPage()) { warmUp(); }
    }

    ready(function () {
        injectStyles();
        hookApiClient();
        refreshHealth();
        onRoute();
        window.addEventListener('hashchange', onRoute);
        setInterval(updateLauncher, 1500);
        setInterval(refreshHealth, 15000);
    });
