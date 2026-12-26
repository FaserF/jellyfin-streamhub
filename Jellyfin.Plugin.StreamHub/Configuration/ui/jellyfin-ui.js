/* FaserF Universal Jellyfin Plugin UI Kit (Zero-Dependency ES/Global Helper) */
(function (globalScope) {
  'use strict';

  function runViewTransition(updateDom) {
    var reduced = typeof globalScope.matchMedia === 'function' &&
      globalScope.matchMedia('(prefers-reduced-motion: reduce)').matches;
    if (reduced || !document || typeof document.startViewTransition !== 'function') {
      return Promise.resolve().then(updateDom);
    }
    try {
      var vt = document.startViewTransition(updateDom);
      return Promise.resolve(vt && (vt.finished || vt.updateCallbackDone)).then(function () {}, function () {});
    } catch (_e) {
      updateDom();
      return Promise.resolve();
    }
  }

  function initTabs(root, opts) {
    if (!root) return;
    var tabs = Array.prototype.slice.call(root.querySelectorAll('[data-fj-tab]'));
    var panels = Array.prototype.slice.call(root.querySelectorAll('[data-fj-panel]'));
    var tablist = tabs.length > 0 ? tabs[0].parentElement : null;
    if (tablist && !tablist.getAttribute('role')) {
      tablist.setAttribute('role', 'tablist');
    }
    tabs.forEach(function (t, i) {
      var id = t.getAttribute('data-fj-tab');
      if (!t.id) t.id = 'fj-tab-' + id;
      t.setAttribute('role', 'tab');
      t.setAttribute('aria-controls', 'fj-panel-' + id);
      t.setAttribute('tabindex', i === 0 ? '0' : '-1');
    });
    panels.forEach(function (p) {
      var id = p.getAttribute('data-fj-panel');
      if (!p.id) p.id = 'fj-panel-' + id;
      p.setAttribute('role', 'tabpanel');
      p.setAttribute('aria-labelledby', 'fj-tab-' + id);
    });
    function applyActivation(id, focusTab) {
      tabs.forEach(function (t) {
        var active = t.getAttribute('data-fj-tab') === id;
        t.classList.toggle('active', active);
        t.setAttribute('aria-selected', String(active));
        t.setAttribute('tabindex', active ? '0' : '-1');
        if (active && focusTab && typeof t.focus === 'function') t.focus();
      });
      panels.forEach(function (p) {
        var active = p.getAttribute('data-fj-panel') === id;
        p.classList.toggle('active', active);
        p.hidden = !active;
      });
      if (opts && typeof opts.onChange === 'function') {
        opts.onChange(id);
      }
    }
    function activate(id, focusTab, immediate) {
      if (immediate) {
        applyActivation(id, focusTab);
      } else {
        runViewTransition(function () { applyActivation(id, focusTab); });
      }
    }
    tabs.forEach(function (t, idx) {
      t.addEventListener('click', function () {
        activate(t.getAttribute('data-fj-tab'), false);
      });
      t.addEventListener('keydown', function (e) {
        var nextIdx = -1;
        if (e.key === 'ArrowRight' || e.key === 'ArrowDown') nextIdx = (idx + 1) % tabs.length;
        else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') nextIdx = (idx - 1 + tabs.length) % tabs.length;
        else if (e.key === 'Home') nextIdx = 0;
        else if (e.key === 'End') nextIdx = tabs.length - 1;
        if (nextIdx >= 0) {
          e.preventDefault();
          activate(tabs[nextIdx].getAttribute('data-fj-tab'), true);
        }
      });
    });
    if (opts && opts.defaultTab) {
      activate(opts.defaultTab, false, true);
    } else if (tabs.length > 0) {
      activate(tabs[0].getAttribute('data-fj-tab'), false, true);
    }
    return { activate: activate };
  }

  function showToast(message, variant) {
    var existing = document.querySelector('.fj-toast');
    if (existing) existing.remove();
    var isError = variant === 'error';
    var el = document.createElement('div');
    el.className = 'fj-toast';
    el.setAttribute('role', isError ? 'alert' : 'status');
    el.setAttribute('aria-live', isError ? 'assertive' : 'polite');
    if (isError) el.style.borderColor = 'var(--faserf-err)';
    if (variant === 'ok') el.style.borderColor = 'var(--faserf-ok)';
    var msg = document.createElement('span');
    msg.textContent = message;
    el.appendChild(msg);
    var closeBtn = document.createElement('button');
    closeBtn.type = 'button';
    closeBtn.className = 'fj-toast-close';
    closeBtn.setAttribute('aria-label', 'Dismiss notification');
    closeBtn.textContent = '✕';
    closeBtn.addEventListener('click', function () {
      if (el.parentNode) el.remove();
    });
    el.appendChild(closeBtn);
    document.body.appendChild(el);
    if (!isError) {
      setTimeout(function () {
        if (el.parentNode) el.remove();
      }, 3200);
    }
    return el;
  }

  function confirmModal(opts) {
    var options = opts || {};
    var prevFocus = document.activeElement;
    return new Promise(function (resolve) {
      var dlg = document.createElement('dialog');
      dlg.className = 'fj-dialog';
      var titleId = 'fj-confirm-title-' + Math.random().toString(36).slice(2, 8);
      dlg.setAttribute('aria-labelledby', titleId);
      var title = document.createElement('h3');
      title.id = titleId;
      title.textContent = options.title || 'Confirm action';
      title.style.margin = '0 0 8px';
      var body = document.createElement('p');
      body.className = 'fj-card-sub';
      body.textContent = options.message || 'Are you sure?';
      var actions = document.createElement('div');
      actions.className = 'fj-actions';
      actions.style.justifyContent = 'flex-end';
      var cancelBtn = document.createElement('button');
      cancelBtn.type = 'button';
      cancelBtn.className = 'fj-btn';
      cancelBtn.textContent = options.cancelLabel || 'Cancel';
      var okBtn = document.createElement('button');
      okBtn.type = 'button';
      okBtn.className = options.danger ? 'fj-btn fj-btn-danger' : 'fj-btn fj-btn-primary';
      okBtn.textContent = options.confirmLabel || 'Confirm';
      function finish(result) {
        if (dlg.open && typeof dlg.close === 'function') dlg.close();
        if (dlg.parentNode) dlg.remove();
        if (prevFocus && typeof prevFocus.focus === 'function') prevFocus.focus();
        resolve(result);
      }
      cancelBtn.addEventListener('click', function () { finish(false); });
      okBtn.addEventListener('click', function () { finish(true); });
      dlg.addEventListener('cancel', function (e) { e.preventDefault(); finish(false); });
      dlg.addEventListener('click', function (e) { if (e.target === dlg) finish(false); });
      actions.appendChild(cancelBtn);
      actions.appendChild(okBtn);
      dlg.appendChild(title);
      dlg.appendChild(body);
      dlg.appendChild(actions);
      document.body.appendChild(dlg);
      if (typeof dlg.showModal === 'function') dlg.showModal();
      else dlg.setAttribute('open', '');
      okBtn.focus();
    });
  }

  function apiFetch(path, options) {
    var apiClient = globalScope.ApiClient;
    var url = apiClient && typeof apiClient.getUrl === 'function' ? apiClient.getUrl(path) : path;
    var headers = Object.assign({ 'Content-Type': 'application/json' }, (options && options.headers) || {});
    if (apiClient && typeof apiClient.accessToken === 'function' && apiClient.accessToken()) {
      headers['X-Emby-Token'] = apiClient.accessToken();
    }
    return fetch(url, Object.assign({}, options || {}, { headers: headers })).then(function (resp) {
      if (!resp.ok) {
        return resp.text().then(function (txt) {
          throw new Error('HTTP ' + resp.status + ': ' + (txt || resp.statusText));
        });
      }
      var ct = resp.headers.get('content-type') || '';
      return ct.indexOf('json') >= 0 ? resp.json() : resp.text();
    });
  }

  function clearNode(node) {
    if (typeof node.replaceChildren === 'function') node.replaceChildren();
    else while (node.firstChild) node.removeChild(node.firstChild);
  }

  function renderStatsGrid(container, stats) {
    if (!container) return;
    clearNode(container);
    if (!stats || stats.length === 0) {
      var empty = document.createElement('div');
      empty.className = 'fj-card';
      empty.setAttribute('role', 'status');
      empty.textContent = 'No stats available.';
      container.appendChild(empty);
      return;
    }
    var grid = document.createElement('div');
    grid.className = 'fj-grid';
    (stats || []).forEach(function (st) {
      var card = document.createElement('div');
      card.className = 'fj-card';
      var label = document.createElement('div');
      label.className = 'fj-stat-label';
      label.textContent = st.label || '';
      var val = document.createElement('div');
      val.className = 'fj-stat-val';
      val.textContent = String(st.value ?? '0');
      card.appendChild(label);
      card.appendChild(val);
      if (st.sub) {
        var sub = document.createElement('div');
        sub.className = 'fj-card-sub';
        sub.style.margin = '4px 0 0';
        sub.textContent = st.sub;
        card.appendChild(sub);
      }
      grid.appendChild(card);
    });
    container.appendChild(grid);
  }

  function fmtValue(val, fallback) {
    var fb = fallback == null ? '—' : fallback;
    if (val === null || val === undefined) return fb;
    if (typeof val === 'number') return Number.isFinite(val) ? String(val) : fb;
    if (typeof val === 'string') return val.trim() ? val : fb;
    if (val instanceof Date) return Number.isNaN(val.getTime()) ? fb : val.toLocaleDateString();
    if (typeof val === 'object') return fb;
    return String(val);
  }

  function renderState(container, state, opts) {
    if (!container) return;
    clearNode(container);
    var box = document.createElement('div');
    box.className = 'fj-card';
    box.setAttribute('role', state === 'error' ? 'alert' : 'status');
    var options = opts || {};
    if (state === 'loading') {
      box.textContent = options.message || 'Loading...';
      box.classList.add('fj-skeleton-box');
    } else if (state === 'error') {
      var errTitle = document.createElement('strong');
      errTitle.textContent = options.title || 'Failed to load data';
      errTitle.style.color = 'var(--faserf-err)';
      var errMsg = document.createElement('p');
      errMsg.className = 'fj-card-sub';
      errMsg.textContent = fmtValue(options.message, 'An unexpected error occurred.');
      box.appendChild(errTitle);
      box.appendChild(errMsg);
      if (typeof options.onRetry === 'function') {
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'fj-btn fj-btn-primary';
        btn.textContent = options.retryLabel || 'Retry';
        btn.addEventListener('click', options.onRetry);
        box.appendChild(btn);
      }
    } else {
      box.textContent = options.message || 'No data available.';
    }
    container.appendChild(box);
  }

  function escHtml(val) {
    return String(val == null ? '' : val)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  globalScope.FaserFJellyfinUI = {
    initTabs: initTabs,
    runViewTransition: runViewTransition,
    showToast: showToast,
    confirmModal: confirmModal,
    apiFetch: apiFetch,
    renderStatsGrid: renderStatsGrid,
    renderState: renderState,
    fmt: fmtValue,
    escHtml: escHtml
  };
})(typeof window !== 'undefined' ? window : globalThis);
