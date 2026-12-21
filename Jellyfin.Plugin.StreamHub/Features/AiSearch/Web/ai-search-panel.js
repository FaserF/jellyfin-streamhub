    // ----------------------------------------------------------- rendering ---

    var overlay = null;
    var els = {};
    var lastRun = null;
    var loadTimer = null;
    var historyCache = [];

    function cacheHistory(list) { historyCache = list || []; }

    // User preferences (persisted, best-effort, some webviews block storage).
    var prefs = { personalize: readPref('aisPersonalize', true), scope: readStr('aisScope', 'movies') };
    function readPref(key, def) {
        try { var v = window.localStorage.getItem(key); return v === null ? def : v === '1'; } catch (e) { return def; }
    }
    function writePref(key, on) {
        try { window.localStorage.setItem(key, on ? '1' : '0'); } catch (e) { }
    }
    function readStr(key, def) {
        try { var v = window.localStorage.getItem(key); return v === null ? def : v; } catch (e) { return def; }
    }
    function writeStr(key, val) {
        try { window.localStorage.setItem(key, val); } catch (e) { }
    }
    function scopeHtml() {
        var s = t();
        return '<div class="ais-seg" role="tablist">' +
            '<button class="ais-segbtn' + (prefs.scope === 'movies' ? ' sel' : '') + '" data-scope="movies">' + esc(s.scopeMovies) + '</button>' +
            '<button class="ais-segbtn' + (prefs.scope === 'tv' ? ' sel' : '') + '" data-scope="tv">' + esc(s.scopeTv) + '</button>' +
            '</div>';
    }
    function wireScope(root) {
        root.querySelectorAll('.ais-segbtn').forEach(function (btn) {
            btn.addEventListener('click', function () {
                prefs.scope = btn.getAttribute('data-scope');
                writeStr('aisScope', prefs.scope);
                root.querySelectorAll('.ais-segbtn').forEach(function (b) {
                    b.classList.toggle('sel', b.getAttribute('data-scope') === prefs.scope);
                });
            });
        });
    }
    function toggleHtml(key, label, on) {
        return '<button class="ais-pref" data-tgl="' + key + '" data-on="' + (on ? '1' : '0') + '" aria-pressed="' + (on ? 'true' : 'false') + '">' +
            '<span class="ais-switch"></span><span>' + esc(label) + '</span></button>';
    }
    function wireToggle(root, key, onChange) {
        var btn = root.querySelector('.ais-pref[data-tgl="' + key + '"]');
        if (!btn) { return; }
        btn.addEventListener('click', function () {
            var on = btn.getAttribute('data-on') !== '1';
            btn.setAttribute('data-on', on ? '1' : '0');
            btn.setAttribute('aria-pressed', on ? 'true' : 'false');
            onChange(on);
        });
    }

    function frag(html) { var d = document.createElement('div'); d.innerHTML = html; return d; }

    function closePanel() {
        stopLoader();
        if (overlay && overlay.parentNode) { overlay.parentNode.removeChild(overlay); }
        overlay = null; els = {};
        document.removeEventListener('keydown', onKey);
    }

    // The page behind the popup must not scroll, but locking it with
    // overflow:hidden on <html> makes Jellyfin lose the user's place. Instead,
    // swallow wheel and touch scrolling that would leave the popup's own list.
    function keepScrollInPanel(e) {
        var body = els.body;
        var inside = body && body.contains(e.target);
        if (!inside) { e.preventDefault(); return; }
        if (e.type !== 'wheel') { return; }
        var atTop = body.scrollTop <= 0;
        var atBottom = body.scrollTop + body.clientHeight >= body.scrollHeight - 1;
        if ((e.deltaY < 0 && atTop) || (e.deltaY > 0 && atBottom)) { e.preventDefault(); }
    }

    function onKey(e) { if (overlay && e.key === 'Escape') { closePanel(); } }

    function openPanel() {
        if (overlay) { return; }
        warmUp();
        var s = t();
        overlay = document.createElement('div');
        overlay.className = 'ais-overlay';
        overlay.innerHTML =
            '<div class="ais-panel" role="dialog" aria-label="' + esc(s.title) + '">' +
            '<div class="ais-head">' +
            '<button class="ais-icbtn ais-back" title="' + esc(s.back) + '" style="display:none">' + IC.back + '</button>' +
            '<div class="ais-brand"><span class="ais-mark">' + IC.sparkle + '</span><span class="ais-ttl">' + esc(s.title) + '</span></div>' +
            '<span class="ais-spacer"></span>' +
            '<button class="ais-icbtn ais-close" title="' + esc(s.close) + '">' + IC.close + '</button>' +
            '</div>' +
            '<div class="ais-body"><div class="ais-composer"></div><div class="ais-content"></div></div>' +
            '</div>';
        document.body.appendChild(overlay);

        els.panel = overlay.querySelector('.ais-panel');
        els.body = overlay.querySelector('.ais-body');
        overlay.addEventListener('wheel', keepScrollInPanel, { passive: false });
        overlay.addEventListener('touchmove', keepScrollInPanel, { passive: false });
        els.back = overlay.querySelector('.ais-back');
        els.composer = overlay.querySelector('.ais-composer');
        els.content = overlay.querySelector('.ais-content');

        overlay.addEventListener('click', function (e) { if (e.target === overlay) { closePanel(); } });
        els.panel.addEventListener('click', function (e) { e.stopPropagation(); });
        overlay.querySelector('.ais-close').addEventListener('click', closePanel);
        els.back.addEventListener('click', goHome);
        document.addEventListener('keydown', onKey);

        goHome();
    }

    function showBack(on) { els.back.style.display = on ? 'flex' : 'none'; }

    function goHome() { showBack(false); setActions(); renderHistory(); }

    function setActions() {
        var s = t();
        els.composer.innerHTML =
            '<div class="ais-actions ais-anim-actions" id="aisActions">' +
            '<button class="ais-pill primary" data-a="search">' + IC.sparkle + '<span class="lbl">' + esc(s.search) + '</span></button>' +
            '<button class="ais-pill" data-a="surprise">' + IC.dice + '<span class="lbl">' + esc(s.surprise) + '</span></button>' +
            '<button class="ais-pill" data-a="collection">' + IC.layers + '<span class="lbl">' + esc(s.collection) + '</span></button>' +
            '</div>' +
            '<div class="ais-surprisebar" id="aisSurprisePrefs">' +
            scopeHtml() + toggleHtml('personalize', s.personalize, prefs.personalize) +
            '</div>';

        var actionsEl = els.composer.querySelector('#aisActions');
        var prefsBar = els.composer.querySelector('#aisSurprisePrefs');
        wireScope(els.composer);
        wireToggle(els.composer, 'personalize', function (on) { prefs.personalize = on; writePref('aisPersonalize', on); });

        var expanded = false;
        function expand() {
            expanded = true;
            showBack(true);
            actionsEl.classList.add('exp');
            requestAnimationFrame(function () { prefsBar.classList.add('show'); });
        }

        els.composer.querySelector('[data-a="search"]').addEventListener('click', function () { setInput(false); });
        els.composer.querySelector('[data-a="collection"]').addEventListener('click', function () { setInput(true); });
        els.composer.querySelector('[data-a="surprise"]').addEventListener('click', function () {
            if (!expanded) { expand(); return; }
            doSurprise();
        });
    }

    // Grows the textarea with its content up to two lines, then it scrolls.
    function autoGrow(el) { el.style.height = 'auto'; el.style.height = Math.min(el.scrollHeight, 40) + 'px'; }

    // Builds the compact input bar. Reused when collapsing the interview quiz
    // back down (value prefilled, focus suppressed) so results never overlap it.
    function renderInputBar(collection, value, focus) {
        var s = t();
        els.composer.innerHTML =
            '<div class="ais-inputwrap">' +
            (collection ? '<span class="ais-badge2">' + esc(s.collection) + '</span>' : '') +
            '<textarea class="ais-input" rows="1" placeholder="' + esc(collection ? s.collectionPlaceholder : s.placeholder) + '"></textarea>' +
            (collection ? '' : '<button class="ais-help" data-a="help">' + IC.help + '<span class="ais-helptxt">' + esc(s.helpMe) + '</span></button>') +
            '<button class="ais-submit" data-a="submit" aria-label="' + esc(s.search) + '">' + IC.send + '</button>' +
            '</div>' +
            '<div class="ais-prefs">' + scopeHtml() + toggleHtml('personalize', s.personalize, prefs.personalize) + '</div>';
        var input = els.composer.querySelector('.ais-input');
        if (value) { input.value = value; }
        var submit = function () { var q = input.value.trim(); if (q) { runSearch(q, { collection: collection }); } };
        els.composer.querySelector('[data-a="submit"]').addEventListener('click', submit);
        wireScope(els.composer);
        wireToggle(els.composer, 'personalize', function (on) { prefs.personalize = on; writePref('aisPersonalize', on); });
        var help = els.composer.querySelector('[data-a="help"]');
        if (help) { help.addEventListener('click', setInterview); }
        input.addEventListener('input', function () { autoGrow(input); });
        input.addEventListener('keydown', function (e) { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); submit(); } });
        autoGrow(input);
        if (focus !== false) { setTimeout(function () { input.focus({ preventScroll: true }); }, 60); }
        return input;
    }

    function setInput(collection) { showBack(true); renderInputBar(collection, '', true); }

    // "Help me choose": if the user already typed something, ask the model for
    // questions tailored to it; otherwise fall back to the generic quiz.
    function setInterview() {
        var input = els.composer.querySelector('.ais-input');
        var initial = input ? input.value.trim() : '';
        showBack(true);
        els.content.innerHTML = '';
        if (!initial) { renderStaticInterview(); return; }
        var s = t();
        els.composer.innerHTML =
            '<div class="ais-preparing"><div class="ais-spin"></div><span>' + esc(s.preparing) + '...</span></div>';
        getInterview(initial)
            .then(function (questions) {
                if (!questions || !questions.length) { renderStaticInterview(); return; }
                renderDynamicInterview(initial, questions);
            })
            .catch(function () { renderStaticInterview(); });
    }

    // Wires single-select chips (one pick per data-k group) writing into `answers`.
    function wireQuiz(answers) {
        els.composer.querySelectorAll('.ais-chip').forEach(function (chip) {
            chip.addEventListener('click', function () {
                var k = chip.getAttribute('data-k');
                els.composer.querySelectorAll('.ais-chip[data-k="' + k + '"]').forEach(function (c) { c.classList.remove('sel'); });
                chip.classList.add('sel');
                answers[k] = chip.getAttribute('data-v');
            });
        });
    }

    function renderStaticInterview() {
        var s = t();
        var answers = { mood: null, time: null, seen: null };
        function group(key, label, opts) {
            var chips = opts.map(function (o) { return '<button class="ais-chip" data-k="' + key + '" data-v="' + o[0] + '">' + esc(o[1]) + '</button>'; }).join('');
            return '<div class="ais-q"><label>' + esc(label) + '</label><div class="ais-chips">' + chips + '</div></div>';
        }
        els.composer.innerHTML =
            '<div class="ais-quiz">' +
            group('mood', s.q1, s.q1opts) + group('time', s.q2, s.q2opts) + group('seen', s.q3, s.q3opts) +
            '<div><button class="ais-savebtn" data-a="go" style="height:40px;padding:0 18px">' + IC.sparkle + esc(s.go) + '</button></div>' +
            '</div>';
        wireQuiz(answers);
        els.composer.querySelector('[data-a="go"]').addEventListener('click', function () {
            var prompt = interviewPrompt(answers);
            renderInputBar(false, prompt, false);
            runSearch(prompt, { includeWatched: answers.seen === 'rewatch' });
        });
    }

    function renderDynamicInterview(initial, questions) {
        var s = t();
        var answers = {};
        var groups = questions.map(function (q, qi) {
            var chips = (q.options || []).map(function (opt) {
                return '<button class="ais-chip" data-k="q' + qi + '" data-v="' + esc(opt) + '">' + esc(opt) + '</button>';
            }).join('');
            return '<div class="ais-q"><label>' + esc(q.label) + '</label><div class="ais-chips">' + chips + '</div></div>';
        }).join('');
        els.composer.innerHTML =
            '<div class="ais-quiz"><div class="ais-refine">' + esc(s.refine) + '</div>' + groups +
            '<div><button class="ais-savebtn" data-a="go" style="height:40px;padding:0 18px">' + IC.sparkle + esc(s.go) + '</button></div>' +
            '</div>';
        wireQuiz(answers);
        els.composer.querySelector('[data-a="go"]').addEventListener('click', function () {
            var picks = Object.keys(answers).map(function (k) { return answers[k]; }).filter(Boolean);
            var prompt = initial;
            if (picks.length) { prompt += (isFrench() ? '. Préférences : ' : '. Preferences: ') + picks.join(', ') + '.'; }
            renderInputBar(false, prompt, false);
            runSearch(prompt, {});
        });
    }

    function doSurprise() { showBack(true); setActions(); runSearch('', { server: 'surprise' }); }

